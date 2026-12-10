using System.Runtime.InteropServices;
using System.Text;

namespace AcrLauncher.Content.Tuner.Lab;

/// <summary>
/// The game's own FMOD Studio runtime (Engine/Plugins/fmod/FMODStudio/Binaries/Win64: fmod.dll + fmodstudio.dll 2.03),
/// called through function pointers. Port of the sound lab's fmod.py. Read-only on the banks.
/// </summary>
public sealed unsafe class FmodStudio : IDisposable
{
    const uint FMOD_VERSION = 0x00020314;
    const int OUT_NOSOUND = 2;
    const uint STUDIO_INIT_SYNCHRONOUS_UPDATE = 0x2;

    [StructLayout(LayoutKind.Sequential)] public struct Vec { public float X, Y, Z; public Vec(double x, double y, double z) { X = (float)x; Y = (float)y; Z = (float)z; } }
    [StructLayout(LayoutKind.Sequential)] public struct Attr3D { public Vec Position, Velocity, Forward, Up; }
    [StructLayout(LayoutKind.Sequential)] struct Guid16 { public uint D1; public ushort D2, D3; public ulong D4; }
    [StructLayout(LayoutKind.Sequential)] struct ParamDesc
    {
        public IntPtr Name; public uint Id1, Id2; public float Min, Max, Default; public int Type; public uint Flags; public Guid16 Guid;
    }

    public static Attr3D Attr((double, double, double) pos, (double, double, double) vel, (double, double, double) fwd, (double, double, double) up) =>
        new() { Position = new(pos.Item1, pos.Item2, pos.Item3), Velocity = new(vel.Item1, vel.Item2, vel.Item3),
                Forward = new(fwd.Item1, fwd.Item2, fwd.Item3), Up = new(up.Item1, up.Item2, up.Item3) };

    /// <summary>The folder of the game's FMOD runtime.</summary>
    public static string DllDir(string gameRoot) => Path.Combine(gameRoot, "Engine", "Plugins", "fmod", "FMODStudio", "Binaries", "Win64");

    readonly IntPtr _core, _studio;
    readonly IntPtr _sys, _coreSys;
    readonly List<IntPtr> _banks = [];

    // studio
    readonly delegate* unmanaged<IntPtr*, uint, int> _create;
    readonly delegate* unmanaged<IntPtr, IntPtr*, int> _getCore;
    readonly delegate* unmanaged<IntPtr, int, uint, uint, IntPtr, int> _init;
    readonly delegate* unmanaged<IntPtr, byte*, uint, IntPtr*, int> _loadBank;
    readonly delegate* unmanaged<IntPtr, int> _loadSamples;
    readonly delegate* unmanaged<IntPtr, int*, int> _sampleState;
    readonly delegate* unmanaged<IntPtr, int> _update;
    readonly delegate* unmanaged<IntPtr, int*, int> _eventCount;
    readonly delegate* unmanaged<IntPtr, IntPtr*, int, int*, int> _eventList;
    readonly delegate* unmanaged<IntPtr, byte*, int, int*, int> _evPath;
    readonly delegate* unmanaged<IntPtr, Guid16*, int> _evId;
    readonly delegate* unmanaged<IntPtr, byte*, IntPtr*, int> _getEvent;
    readonly delegate* unmanaged<IntPtr, IntPtr*, int> _createInst;
    readonly delegate* unmanaged<IntPtr, byte*, float, int, int> _setGlobal;
    readonly delegate* unmanaged<IntPtr, byte*, float*, float*, int> _getGlobal;
    readonly delegate* unmanaged<IntPtr, int*, int> _globalCount;
    readonly delegate* unmanaged<IntPtr, ParamDesc*, int, int*, int> _globalList;
    readonly delegate* unmanaged<IntPtr, int, Attr3D*, Vec*, int> _setListener;
    readonly delegate* unmanaged<IntPtr, byte*, IntPtr*, int> _getBus;
    readonly delegate* unmanaged<IntPtr, float, int> _busVolume;
    readonly delegate* unmanaged<IntPtr, int> _release;
    // instances
    internal readonly delegate* unmanaged<IntPtr, int> IStart;
    internal readonly delegate* unmanaged<IntPtr, int, int> IStop;
    internal readonly delegate* unmanaged<IntPtr, byte*, float, int, int> ISet;
    internal readonly delegate* unmanaged<IntPtr, Attr3D*, int> ISet3D;
    internal readonly delegate* unmanaged<IntPtr, float, int> IVolume;
    internal readonly delegate* unmanaged<IntPtr, int> IRelease;
    // core
    readonly delegate* unmanaged<IntPtr, int, int> _setOutput;
    readonly delegate* unmanaged<IntPtr, int, int, int, int> _setFormat;

    public sealed class FmodException(string msg) : Exception(msg);

    static void Chk(int r, string what) { if (r != 0) throw new FmodException($"{what}: FMOD_RESULT {r}"); }

    public FmodStudio(string dllDir, bool realtime = true)
    {
        // fmod.dll first, by full path: fmodstudio.dll then finds it already loaded
        _core = NativeLibrary.Load(Path.Combine(dllDir, "fmod.dll"));
        _studio = NativeLibrary.Load(Path.Combine(dllDir, "fmodstudio.dll"));
        IntPtr S(string n) => NativeLibrary.GetExport(_studio, n);
        IntPtr C(string n) => NativeLibrary.GetExport(_core, n);
        _create = (delegate* unmanaged<IntPtr*, uint, int>)S("FMOD_Studio_System_Create");
        _getCore = (delegate* unmanaged<IntPtr, IntPtr*, int>)S("FMOD_Studio_System_GetCoreSystem");
        _init = (delegate* unmanaged<IntPtr, int, uint, uint, IntPtr, int>)S("FMOD_Studio_System_Initialize");
        _loadBank = (delegate* unmanaged<IntPtr, byte*, uint, IntPtr*, int>)S("FMOD_Studio_System_LoadBankFile");
        _loadSamples = (delegate* unmanaged<IntPtr, int>)S("FMOD_Studio_Bank_LoadSampleData");
        _sampleState = (delegate* unmanaged<IntPtr, int*, int>)S("FMOD_Studio_Bank_GetSampleLoadingState");
        _update = (delegate* unmanaged<IntPtr, int>)S("FMOD_Studio_System_Update");
        _eventCount = (delegate* unmanaged<IntPtr, int*, int>)S("FMOD_Studio_Bank_GetEventCount");
        _eventList = (delegate* unmanaged<IntPtr, IntPtr*, int, int*, int>)S("FMOD_Studio_Bank_GetEventList");
        _evPath = (delegate* unmanaged<IntPtr, byte*, int, int*, int>)S("FMOD_Studio_EventDescription_GetPath");
        _evId = (delegate* unmanaged<IntPtr, Guid16*, int>)S("FMOD_Studio_EventDescription_GetID");
        _getEvent = (delegate* unmanaged<IntPtr, byte*, IntPtr*, int>)S("FMOD_Studio_System_GetEvent");
        _createInst = (delegate* unmanaged<IntPtr, IntPtr*, int>)S("FMOD_Studio_EventDescription_CreateInstance");
        _setGlobal = (delegate* unmanaged<IntPtr, byte*, float, int, int>)S("FMOD_Studio_System_SetParameterByName");
        _getGlobal = (delegate* unmanaged<IntPtr, byte*, float*, float*, int>)S("FMOD_Studio_System_GetParameterByName");
        _globalCount = (delegate* unmanaged<IntPtr, int*, int>)S("FMOD_Studio_System_GetParameterDescriptionCount");
        _globalList = (delegate* unmanaged<IntPtr, ParamDesc*, int, int*, int>)S("FMOD_Studio_System_GetParameterDescriptionList");
        _setListener = (delegate* unmanaged<IntPtr, int, Attr3D*, Vec*, int>)S("FMOD_Studio_System_SetListenerAttributes");
        _getBus = (delegate* unmanaged<IntPtr, byte*, IntPtr*, int>)S("FMOD_Studio_System_GetBus");
        _busVolume = (delegate* unmanaged<IntPtr, float, int>)S("FMOD_Studio_Bus_SetVolume");
        _release = (delegate* unmanaged<IntPtr, int>)S("FMOD_Studio_System_Release");
        IStart = (delegate* unmanaged<IntPtr, int>)S("FMOD_Studio_EventInstance_Start");
        IStop = (delegate* unmanaged<IntPtr, int, int>)S("FMOD_Studio_EventInstance_Stop");
        ISet = (delegate* unmanaged<IntPtr, byte*, float, int, int>)S("FMOD_Studio_EventInstance_SetParameterByName");
        ISet3D = (delegate* unmanaged<IntPtr, Attr3D*, int>)S("FMOD_Studio_EventInstance_Set3DAttributes");
        IVolume = (delegate* unmanaged<IntPtr, float, int>)S("FMOD_Studio_EventInstance_SetVolume");
        IRelease = (delegate* unmanaged<IntPtr, int>)S("FMOD_Studio_EventInstance_Release");
        _setOutput = (delegate* unmanaged<IntPtr, int, int>)C("FMOD_System_SetOutput");
        _setFormat = (delegate* unmanaged<IntPtr, int, int, int, int>)C("FMOD_System_SetSoftwareFormat");

        IntPtr sys, core;
        Chk(_create(&sys, FMOD_VERSION), "System_Create");
        _sys = sys;
        _getCore(sys, &core);
        _coreSys = core;
        if (!realtime) Chk(_setOutput(core, OUT_NOSOUND), "SetOutput");
        _setFormat(core, 48000, 3, 0);  // stereo, like the offline tests
        // synchronous update: stock EngExh banks (REV plugin missing) load only this way; async gives FMOD_RESULT 54
        Chk(_init(sys, 512, STUDIO_INIT_SYNCHRONOUS_UPDATE, 0, IntPtr.Zero), "Initialize");
    }

    static byte[] Z(string s) { var b = Encoding.UTF8.GetBytes(s); Array.Resize(ref b, b.Length + 1); return b; }

    public IntPtr LoadBank(string path, bool samples = true)
    {
        IntPtr b;
        fixed (byte* p = Z(path)) Chk(_loadBank(_sys, p, 0, &b), "LoadBankFile " + path);
        if (samples) _loadSamples(b);
        _banks.Add(b);
        return b;
    }

    public bool WaitLoaded(int rounds = 20000)
    {
        for (var i = 0; i < rounds; i++)
        {
            Update();
            var all = true;
            foreach (var b in _banks)
            {
                int ls;
                if (_sampleState(b, &ls) != 0 || ls < 3) { all = false; break; }
            }
            if (all) return true;
        }
        return false;
    }

    public void Update() => _update(_sys);

    public List<IntPtr> Events(IntPtr bank)
    {
        int n, got;
        _eventCount(bank, &n);
        var arr = new IntPtr[Math.Max(1, n)];
        fixed (IntPtr* a = arr) _eventList(bank, a, n, &got);
        return arr.Take(got).ToList();
    }

    /// <summary>An event's path, or its GUID ("{…}") when the bank has no strings.</summary>
    public string PathOf(IntPtr ed)
    {
        var buf = new byte[512];
        int rl;
        fixed (byte* b = buf)
            if (_evPath(ed, b, 512, &rl) == 0) return Encoding.UTF8.GetString(buf, 0, Math.Max(0, rl - 1));
        Guid16 g;
        _evId(ed, &g);
        var bytes = new byte[16];
        fixed (byte* d = bytes) *(Guid16*)d = g;
        return "{" + new Guid(bytes).ToString() + "}";
    }

    /// <summary>An event by path ("event:/…") or GUID ("{…}").</summary>
    public IntPtr Event(string path)
    {
        IntPtr ed;
        fixed (byte* p = Z(path)) Chk(_getEvent(_sys, p, &ed), "GetEvent " + path);
        return ed;
    }

    public Instance NewInstance(IntPtr ed)
    {
        IntPtr inst;
        Chk(_createInst(ed, &inst), "CreateInstance");
        return new Instance(this, inst);
    }

    public int SetGlobal(string name, double value)
    {
        fixed (byte* p = Z(name)) return _setGlobal(_sys, p, (float)value, 0);
    }

    public double? GetGlobal(string name)
    {
        float v, fv;
        fixed (byte* p = Z(name)) return _getGlobal(_sys, p, &v, &fv) == 0 ? fv : null;
    }

    /// <summary>Names of every global parameter the loaded banks define.</summary>
    public List<string> GlobalNames()
    {
        int n, got;
        if (_globalCount(_sys, &n) != 0 || n <= 0) return [];
        var arr = new ParamDesc[n];
        fixed (ParamDesc* a = arr) if (_globalList(_sys, a, n, &got) != 0) return [];
        return arr.Take(got).Select(d => Marshal.PtrToStringUTF8(d.Name) ?? "").Where(s => s.Length > 0).ToList();
    }

    public void SetListener(Attr3D a) => _setListener(_sys, 0, &a, null);

    public void SetBusVolume(string path, double v)
    {
        IntPtr b;
        fixed (byte* p = Z(path)) Chk(_getBus(_sys, p, &b), "GetBus " + path);
        _busVolume(b, (float)v);
    }

    bool _released;
    public void Dispose()
    {
        if (_released) return;
        _released = true;
        _release(_sys);
    }

    public sealed class Instance(FmodStudio s, IntPtr h)
    {
        public IntPtr Handle => h;
        public void Start() => Chk(s.IStart(h), "Start");
        public void Stop(bool immediate = false) => s.IStop(h, immediate ? 1 : 0);
        public int Set(string name, double value) { fixed (byte* p = Z(name)) return s.ISet(h, p, (float)value, 0); }
        public void Set3D(Attr3D a) => s.ISet3D(h, &a);
        public void SetVolume(double v) => s.IVolume(h, (float)v);
        public void Release() => s.IRelease(h);
    }
}
