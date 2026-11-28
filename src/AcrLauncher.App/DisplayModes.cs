using System.Runtime.InteropServices;

namespace AcrLauncher.App;

/// <summary>The main screen's resolutions as Windows reports them (EnumDisplaySettings), in physical pixels.</summary>
static class DisplayModes
{
    /// <summary>The main screen's current resolution; null when Windows doesn't say.</summary>
    public static (int Width, int Height)? Current()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var m = NewMode();
        return EnumDisplaySettingsW(null, ENUM_CURRENT_SETTINGS, ref m) && m.dmPelsWidth > 0 && m.dmPelsHeight > 0
            ? ((int)m.dmPelsWidth, (int)m.dmPelsHeight) : null;
    }

    /// <summary>Every resolution the main screen offers (each size once, any refresh rate), largest first.</summary>
    public static List<(int Width, int Height)> All(int minWidth = 1280, int minHeight = 720)
    {
        var set = new HashSet<(int, int)>();
        if (OperatingSystem.IsWindows())
        {
            var m = NewMode();
            for (int i = 0; EnumDisplaySettingsW(null, i, ref m); i++)
                if (m.dmPelsWidth >= minWidth && m.dmPelsHeight >= minHeight) set.Add(((int)m.dmPelsWidth, (int)m.dmPelsHeight));
        }
        return set.OrderByDescending(r => (long)r.Item1 * r.Item2).ThenByDescending(r => r.Item1).ToList();
    }

    const int ENUM_CURRENT_SETTINGS = -1;

    static DEVMODEW NewMode() => new() { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool EnumDisplaySettingsW(string? deviceName, int modeNum, ref DEVMODEW devMode);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }
}
