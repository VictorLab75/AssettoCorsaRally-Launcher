using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Native = AcrLauncher.Core.HidInput.Native;

namespace AcrLauncher.Core;

/// <summary>An axis of a game controller: its place in the device's HID value list (1 = first, the order the device
/// describes them), its HID usage (X, Y, Z, Rx…) and its logical range.</summary>
public sealed record HidAxis(int Number, ushort UsagePage, ushort Usage, int Min, int Max, int BitSize)
{
    public string UsageName => UsagePage switch
    {
        0x01 => Usage switch
        {
            0x30 => "X", 0x31 => "Y", 0x32 => "Z", 0x33 => "Rx", 0x34 => "Ry", 0x35 => "Rz",
            0x36 => "Slider", 0x37 => "Dial", 0x38 => "Wheel", 0x39 => "Hat", _ => $"0x{Usage:X2}",
        },
        0x02 => Usage switch { 0xBA => "Rudder", 0xBB => "Throttle", 0xC4 => "Accelerator", 0xC5 => "Brake", 0xC6 => "Clutch", 0xC8 => "Steering", _ => $"Sim 0x{Usage:X2}" },
        _ => $"{UsagePage:X2}:{Usage:X2}",
    };
    public bool IsHat => UsagePage == 0x01 && Usage == 0x39;
}

/// <summary>A game controller seen by Windows (HID joystick, gamepad, multi-axis or simulation device).</summary>
public sealed class HidController : IDisposable
{
    public required string Path { get; init; }
    public required ushort VendorId { get; init; }
    public required ushort ProductId { get; init; }
    public required string Product { get; init; }
    public required IReadOnlyList<HidAxis> Axes { get; init; }
    /// <summary>Button usages (1-based, HID button page).</summary>
    public required IReadOnlyList<int> Buttons { get; init; }
    /// <summary>An Xbox type pad: Windows hands it to games as a gamepad, so the game names its buttons "Gamepad_...", not by number.</summary>
    public bool IsXboxPad => Path.Contains("ig_", StringComparison.OrdinalIgnoreCase);
    /// <summary>"044F_B66E", as the game writes it in its key names.</summary>
    public string Id => $"{VendorId:X4}_{ProductId:X4}";

    readonly object _lock = new();
    readonly int[] _values = new int[64];
    readonly HashSet<int> _pressed = [];
    Task? _task;
    CancellationTokenSource? _cts;
    SafeFileHandle? _handle;
    IntPtr _preparsed;
    int _reportLength;

    /// <summary>Raised on the reader thread when a button goes down.</summary>
    public event Action<HidController, int>? ButtonDown;
    /// <summary>False when the device couldn't be opened, or was lost since (unplugged, switched off): its handle stays
    /// dead when it comes back, <see cref="Start"/> opens a new one.</summary>
    public bool Reading => _task is { IsCompleted: false };

    /// <summary>The axis' value from 0 to 1 (hats: their raw value).</summary>
    public double Value(HidAxis a)
    {
        int v;
        lock (_lock) v = _values[Math.Clamp(a.Number - 1, 0, _values.Length - 1)];
        if (a.IsHat) return v;
        return a.Max == a.Min ? 0 : Math.Clamp((double)(v - a.Min) / (a.Max - a.Min), 0, 1);
    }

    public bool IsPressed(int button) { lock (_lock) return _pressed.Contains(button); }

    /// <summary>Starts reading the device's reports (overlapped, so stopping never waits on a quiet device).</summary>
    public void Start()
    {
        if (Reading) return;
        Dispose(); // what a lost device left
        _handle = Native.CreateFile(Path, Native.GENERIC_READ, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING,
            Native.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        if (_handle.IsInvalid) { _handle.Dispose(); _handle = null; return; }
        if (!Native.HidD_GetPreparsedData(_handle, out _preparsed)) { _handle.Dispose(); _handle = null; return; }
        var caps = new byte[64];
        Native.HidP_GetCaps(_preparsed, caps);
        _reportLength = BitConverter.ToUInt16(caps, 4);
        _cts = new CancellationTokenSource();
        var stream = new FileStream(_handle, FileAccess.Read, 0, isAsync: true);
        _task = Task.Run(() => Loop(stream, _cts.Token));
    }

    async Task Loop(FileStream stream, CancellationToken ct)
    {
        var buf = new byte[Math.Max(_reportLength, 1)];
        var usages = new ushort[256];
        while (!ct.IsCancellationRequested)
        {
            int read;
            try { read = await stream.ReadAsync(buf, ct); }
            catch (Exception e) when (e is OperationCanceledException or IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                // stopped, or the device is gone (a read Windows itself cancels counts too): whoever watches it opens it again
                lock (_lock) _pressed.Clear();
                break;
            }
            if (read == 0) { try { await Task.Delay(200, ct); } catch (OperationCanceledException) { break; } continue; }
            List<int>? down = null;
            lock (_lock)
            {
                foreach (var a in Axes)
                {
                    if (Native.HidP_GetUsageValue(Native.HidP_Input, a.UsagePage, 0, a.Usage, out var raw, _preparsed, buf, (uint)read) != Native.HIDP_STATUS_SUCCESS)
                        continue;
                    var v = (int)raw;
                    if (a.Min < 0 && a.BitSize is > 0 and < 32 && (raw & (1u << (a.BitSize - 1))) != 0) v = (int)(raw | (~0u << a.BitSize)); // signed field
                    _values[Math.Clamp(a.Number - 1, 0, _values.Length - 1)] = v;
                }
                if (Buttons.Count > 0)
                {
                    uint n = (uint)usages.Length;
                    if (Native.HidP_GetUsages(Native.HidP_Input, 0x09, 0, usages, ref n, _preparsed, buf, (uint)read) == Native.HIDP_STATUS_SUCCESS)
                    {
                        var now = new HashSet<int>();
                        for (var i = 0; i < n; i++) now.Add(usages[i]);
                        foreach (var b in now) if (!_pressed.Contains(b)) (down ??= []).Add(b);
                        _pressed.Clear();
                        _pressed.UnionWith(now);
                    }
                }
            }
            if (down != null) foreach (var b in down) ButtonDown?.Invoke(this, b);
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        try { _task?.Wait(500); } catch (AggregateException) { }
        _task = null;
        _handle?.Dispose();
        _handle = null;
        if (_preparsed != IntPtr.Zero) { Native.HidD_FreePreparsedData(_preparsed); _preparsed = IntPtr.Zero; }
        _cts?.Dispose();
        _cts = null;
    }
}

/// <summary>Lists the game controllers plugged in (Windows HID). Only Windows; elsewhere the list is empty.</summary>
public static class HidInput
{
    /// <param name="all">every HID device (checks), not only game controllers.</param>
    public static List<HidController> List(bool all = false)
    {
        var list = new List<HidController>();
        if (!OperatingSystem.IsWindows()) return list;
        Native.HidD_GetHidGuid(out var guid);
        var set = Native.SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, Native.DIGCF_PRESENT | Native.DIGCF_DEVICEINTERFACE);
        if (set == IntPtr.Zero || set == new IntPtr(-1)) return list;
        try
        {
            var iface = new Native.SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<Native.SP_DEVICE_INTERFACE_DATA>() };
            for (uint i = 0; Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref iface); i++)
            {
                Native.SetupDiGetDeviceInterfaceDetail(set, ref iface, IntPtr.Zero, 0, out var size, IntPtr.Zero);
                if (size == 0) continue;
                var detail = Marshal.AllocHGlobal((int)size);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!Native.SetupDiGetDeviceInterfaceDetail(set, ref iface, detail, size, out _, IntPtr.Zero)) continue;
                    var path = Marshal.PtrToStringUni(detail + 4);
                    if (path != null && Describe(path, all) is { } c) list.Add(c);
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        finally { Native.SetupDiDestroyDeviceInfoList(set); }
        return list.GroupBy(c => c.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderBy(c => c.Product, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static HidController? Describe(string path, bool all)
    {
        // no access rights: enough to read the descriptor, even of a device another program holds
        using var h = Native.CreateFile(path, 0, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;
        if (!Native.HidD_GetPreparsedData(h, out var pp)) return null;
        try
        {
            var caps = new byte[64];
            if (Native.HidP_GetCaps(pp, caps) != Native.HIDP_STATUS_SUCCESS) return null;
            var usage = BitConverter.ToUInt16(caps, 0);
            var page = BitConverter.ToUInt16(caps, 2);
            if (!all && !((page == 0x01 && usage is 0x04 or 0x05 or 0x08) || page == 0x02)) return null;
            var nButtonCaps = BitConverter.ToUInt16(caps, 46); // NumberInputButtonCaps
            var nValueCaps = BitConverter.ToUInt16(caps, 48); // NumberInputValueCaps

            var axes = new List<HidAxis>();
            if (nValueCaps > 0)
            {
                var buf = new byte[72 * nValueCaps];
                var n = nValueCaps;
                if (Native.HidP_GetValueCaps(Native.HidP_Input, buf, ref n, pp) == Native.HIDP_STATUS_SUCCESS)
                    for (var i = 0; i < n; i++)
                    {
                        var o = i * 72;
                        var up = BitConverter.ToUInt16(buf, o);
                        var isRange = buf[o + 12] != 0;
                        var bits = BitConverter.ToUInt16(buf, o + 18);
                        var min = BitConverter.ToInt32(buf, o + 40);
                        var max = BitConverter.ToInt32(buf, o + 44);
                        var u0 = BitConverter.ToUInt16(buf, o + 56);
                        var u1 = isRange ? BitConverter.ToUInt16(buf, o + 58) : u0;
                        if (max <= min && bits is > 0 and < 32) { min = 0; max = (1 << bits) - 1; } // unsigned field described as signed
                        for (int u = u0; u <= u1 && axes.Count < 64; u++)
                            axes.Add(new HidAxis(axes.Count + 1, up, (ushort)u, min, max, bits));
                    }
            }
            var buttons = new SortedSet<int>();
            if (nButtonCaps > 0)
            {
                var buf = new byte[72 * nButtonCaps];
                var n = nButtonCaps;
                if (Native.HidP_GetButtonCaps(Native.HidP_Input, buf, ref n, pp) == Native.HIDP_STATUS_SUCCESS)
                    for (var i = 0; i < n; i++)
                    {
                        var o = i * 72;
                        if (BitConverter.ToUInt16(buf, o) != 0x09) continue;
                        var isRange = buf[o + 12] != 0;
                        var u0 = BitConverter.ToUInt16(buf, o + 56);
                        var u1 = isRange ? BitConverter.ToUInt16(buf, o + 58) : u0;
                        for (int u = u0; u <= u1 && buttons.Count < 128; u++) buttons.Add(u);
                    }
            }
            var attrs = new Native.HIDD_ATTRIBUTES { Size = Marshal.SizeOf<Native.HIDD_ATTRIBUTES>() };
            Native.HidD_GetAttributes(h, ref attrs);
            var name = new StringBuilder(256);
            var product = Native.HidD_GetProductString(h, name, name.Capacity * 2) ? name.ToString().Trim() : "";
            return new HidController
            {
                Path = path, VendorId = attrs.VendorID, ProductId = attrs.ProductID,
                Product = product.Length > 0 ? product : $"{attrs.VendorID:X4}:{attrs.ProductID:X4}",
                Axes = axes, Buttons = buttons.ToList(),
            };
        }
        finally { Native.HidD_FreePreparsedData(pp); }
    }

    internal static class Native
    {
        public const uint FILE_FLAG_OVERLAPPED = 0x40000000, GENERIC_READ = 0x80000000, FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;
        public const int DIGCF_PRESENT = 2, DIGCF_DEVICEINTERFACE = 0x10;
        public const int HidP_Input = 0;
        public const int HIDP_STATUS_SUCCESS = 0x00110000;

        [StructLayout(LayoutKind.Sequential)]
        public struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        public struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID; public ushort ProductID; public ushort VersionNumber; }

        [DllImport("hid.dll")] public static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll", SetLastError = true)] public static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr pp);
        [DllImport("hid.dll")] public static extern bool HidD_FreePreparsedData(IntPtr pp);
        [DllImport("hid.dll")] public static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTRIBUTES a);
        [DllImport("hid.dll", CharSet = CharSet.Unicode)] public static extern bool HidD_GetProductString(SafeFileHandle h, StringBuilder s, int len);
        [DllImport("hid.dll")] public static extern int HidP_GetCaps(IntPtr pp, byte[] caps);
        [DllImport("hid.dll")] public static extern int HidP_GetValueCaps(int type, byte[] caps, ref ushort len, IntPtr pp);
        [DllImport("hid.dll")] public static extern int HidP_GetButtonCaps(int type, byte[] caps, ref ushort len, IntPtr pp);
        [DllImport("hid.dll")] public static extern int HidP_GetUsageValue(int type, ushort page, ushort link, ushort usage, out uint value, IntPtr pp, byte[] report, uint len);
        [DllImport("hid.dll")] public static extern int HidP_GetUsages(int type, ushort page, ushort link, ushort[] list, ref uint len, IntPtr pp, byte[] report, uint reportLen);

        [DllImport("setupapi.dll", SetLastError = true)] public static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr w, int flags);
        [DllImport("setupapi.dll", SetLastError = true)] public static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid g, uint i, ref SP_DEVICE_INTERFACE_DATA d);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA d, IntPtr detail, uint size, out uint required, IntPtr info);
        [DllImport("setupapi.dll")] public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr template);
    }
}
