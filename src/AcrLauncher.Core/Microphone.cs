using System.Runtime.InteropServices;

namespace AcrLauncher.Core;

/// <summary>Records the microphone as 16 kHz mono, the format Whisper takes (winmm waveIn; Windows converts the
/// device's own format). Samples are kept in memory until <see cref="Stop"/>.</summary>
public sealed class Microphone : IDisposable
{
    public const int Rate = 16000;
    const int BufferSamples = Rate / 20; // 50 ms per buffer
    const int Buffers = 8;

    readonly List<float> _samples = [];
    readonly object _lock = new();
    IntPtr _handle;
    IntPtr[] _headers = [];
    IntPtr[] _data = [];
    Thread? _thread;
    volatile bool _running;

    /// <summary>Recording inputs as Windows lists them (-1 = the default one).</summary>
    public static List<(int Id, string Name)> Devices()
    {
        var list = new List<(int, string)>();
        if (!OperatingSystem.IsWindows()) return list;
        var n = waveInGetNumDevs();
        for (var i = 0; i < n; i++)
            if (waveInGetDevCapsW((IntPtr)i, out var caps, (uint)Marshal.SizeOf<WAVEINCAPS>()) == 0)
                list.Add((i, caps.szPname));
        return list;
    }

    /// <summary>Loudness of the last 100 ms, 0..1.</summary>
    public float Level { get; private set; }

    public bool Recording => _running;

    /// <summary>Starts recording; returns an error, or null.</summary>
    public string? Start(int device = -1)
    {
        if (_running) return null;
        if (!OperatingSystem.IsWindows()) return "no microphone found"; // recording is Windows only so far
        var fmt = new WAVEFORMATEX { wFormatTag = 1, nChannels = 1, nSamplesPerSec = Rate, wBitsPerSample = 16, nBlockAlign = 2, nAvgBytesPerSec = Rate * 2 };
        var r = waveInOpen(out _handle, device < 0 ? WAVE_MAPPER : (uint)device, ref fmt, IntPtr.Zero, IntPtr.Zero, 0);
        if (r != 0) return r == 2 || r == 6 ? "no microphone found" : $"the microphone couldn't be opened (error {r})";
        lock (_lock) _samples.Clear();
        _headers = new IntPtr[Buffers];
        _data = new IntPtr[Buffers];
        var size = Marshal.SizeOf<WAVEHDR>();
        for (var i = 0; i < Buffers; i++)
        {
            _data[i] = Marshal.AllocHGlobal(BufferSamples * 2);
            _headers[i] = Marshal.AllocHGlobal(size);
            Marshal.StructureToPtr(new WAVEHDR { lpData = _data[i], dwBufferLength = BufferSamples * 2 }, _headers[i], false);
            waveInPrepareHeader(_handle, _headers[i], (uint)size);
            waveInAddBuffer(_handle, _headers[i], (uint)size);
        }
        waveInStart(_handle);
        _running = true;
        _thread = new Thread(Pump) { IsBackground = true, Name = "mic" };
        _thread.Start();
        return null;
    }

    void Pump()
    {
        var size = (uint)Marshal.SizeOf<WAVEHDR>();
        while (_running)
        {
            Collect(true, size);
            Thread.Sleep(15);
        }
    }

    void Collect(bool requeue, uint size)
    {
        foreach (var h in _headers)
        {
            var hdr = Marshal.PtrToStructure<WAVEHDR>(h);
            if ((hdr.dwFlags & WHDR_DONE) == 0) continue;
            var n = (int)hdr.dwBytesRecorded / 2;
            if (n > 0)
            {
                var raw = new short[n];
                Marshal.Copy(hdr.lpData, raw, 0, n);
                lock (_lock)
                {
                    foreach (var s in raw) _samples.Add(s / 32768f);
                    var from = Math.Max(0, _samples.Count - Rate / 10);
                    double sum = 0;
                    for (var i = from; i < _samples.Count; i++) sum += _samples[i] * _samples[i];
                    Level = (float)Math.Min(1, Math.Sqrt(sum / Math.Max(1, _samples.Count - from)) * 5);
                }
            }
            hdr.dwFlags &= ~WHDR_DONE;
            hdr.dwBytesRecorded = 0;
            Marshal.StructureToPtr(hdr, h, false);
            if (requeue && _running) waveInAddBuffer(_handle, h, size);
        }
    }

    /// <summary>What has been recorded so far.</summary>
    public float[] Snapshot() { lock (_lock) return [.. _samples]; }

    /// <summary>Stops and returns everything recorded.</summary>
    public float[] Stop()
    {
        if (!_running && _handle == IntPtr.Zero) return Snapshot();
        _running = false;
        _thread?.Join(500);
        var size = (uint)Marshal.SizeOf<WAVEHDR>();
        waveInStop(_handle);
        waveInReset(_handle); // hands back the buffers still queued
        Collect(false, size);
        foreach (var h in _headers) { waveInUnprepareHeader(_handle, h, size); Marshal.FreeHGlobal(h); }
        foreach (var d in _data) Marshal.FreeHGlobal(d);
        _headers = []; _data = [];
        waveInClose(_handle);
        _handle = IntPtr.Zero;
        Level = 0;
        return Snapshot();
    }

    public void Dispose() { if (_handle != IntPtr.Zero) Stop(); }

    /// <summary>Loudness of a whole clip, 0..1 (the same scale as <see cref="Level"/>).</summary>
    public static float LevelOf(ReadOnlySpan<float> samples)
    {
        if (samples.Length == 0) return 0;
        double sum = 0;
        foreach (var s in samples) sum += s * s;
        return (float)Math.Min(1, Math.Sqrt(sum / samples.Length) * 5);
    }

    const uint WAVE_MAPPER = 0xFFFFFFFF;
    const int WHDR_DONE = 1;

    [StructLayout(LayoutKind.Sequential)]
    struct WAVEFORMATEX { public ushort wFormatTag, nChannels; public uint nSamplesPerSec, nAvgBytesPerSec; public ushort nBlockAlign, wBitsPerSample, cbSize; }

    [StructLayout(LayoutKind.Sequential)]
    struct WAVEHDR { public IntPtr lpData; public uint dwBufferLength, dwBytesRecorded; public IntPtr dwUser; public int dwFlags; public uint dwLoops; public IntPtr lpNext, reserved; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WAVEINCAPS { public ushort wMid, wPid; public uint vDriverVersion; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname; public uint dwFormats; public ushort wChannels, wReserved1; }

    [DllImport("winmm.dll")] static extern int waveInGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int waveInGetDevCapsW(IntPtr id, out WAVEINCAPS caps, uint size);
    [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr h, uint id, ref WAVEFORMATEX fmt, IntPtr cb, IntPtr inst, uint flags);
    [DllImport("winmm.dll")] static extern int waveInPrepareHeader(IntPtr h, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(IntPtr h, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] static extern int waveInAddBuffer(IntPtr h, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] static extern int waveInStart(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveInStop(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveInReset(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveInClose(IntPtr h);
}
