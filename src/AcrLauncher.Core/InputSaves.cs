using System.Text;

namespace AcrLauncher.Core;

/// <summary>One of the game's bindings: an action (Gas, GearUp…), the key it's on
/// ("GenericUSBController_Axis3_DDFD_6011", "Gamepad_FaceButton_Bottom", "W") and the device.</summary>
public sealed record InputBinding(string Action, string Key, string InputClass, string DeviceId, int DeviceType)
{
    /// <summary>"DDFD_6011" when the key is on a USB controller (the game's key names end with VID_PID).</summary>
    public string? Usb => Key.StartsWith("GenericUSBController_", StringComparison.OrdinalIgnoreCase) && Key.Split('_') is { Length: >= 4 } p
        ? p[^2] + "_" + p[^1] : null;
    /// <summary>"Axis3" or "Button12" of a USB controller key.</summary>
    public string? UsbInput => Usb != null ? Key.Split('_')[1] : null;
    public string DeviceText => DeviceType switch { 1 => "Keyboard / mouse", 2 => "Gamepad", 5 => "Wheel", _ => InputClass };
}

/// <summary>
/// Read-only views of the game's input saves (%LOCALAPPDATA%\acr\Saved\SaveGames): the bindings of the current
/// profile (EnhancedInputUserSettings.sav, the profile list after the tagged properties) and the wheel settings
/// (DISettings in PlayerDataSaveSlot.sav, GameOptions.Controller). Nothing here writes a save.
/// </summary>
public static class InputSaves
{
    public static string Dir => Path.Combine(GameFolders.LocalAppData, "acr", "Saved", "SaveGames");
    public static string BindingsPath => Path.Combine(Dir, "EnhancedInputUserSettings.sav");
    const string ProfileClass = "/Script/acr.AcrEnhancedPlayerMappableKeyProfile";
    const string ProfilePrefix = "InputUserSettings.Profiles.";

    sealed class Reader(byte[] d, int p)
    {
        public int P = p;
        public bool Ok => P >= 0 && P <= d.Length;
        public int I32() { if (P + 4 > d.Length) throw new EndOfStreamException(); var v = BitConverter.ToInt32(d, P); P += 4; return v; }
        public byte U8() { if (P >= d.Length) throw new EndOfStreamException(); return d[P++]; }
        public float F32() { if (P + 4 > d.Length) throw new EndOfStreamException(); var v = BitConverter.ToSingle(d, P); P += 4; return v; }
        public string Str()
        {
            var n = I32();
            if (n == 0) return "";
            if (n == int.MinValue) throw new InvalidDataException("bad string"); // it has no positive: 00 00 00 80, a -0.0 in the save
            if (n > 0)
            {
                if (n > 4096 || P + n > d.Length) throw new InvalidDataException("bad string");
                var s = Encoding.Latin1.GetString(d, P, n - 1); P += n; return s;
            }
            n = -n;
            if (n > 4096 || P + n * 2 > d.Length) throw new InvalidDataException("bad string");
            var u = Encoding.Unicode.GetString(d, P, (n - 1) * 2); P += n * 2; return u;
        }
    }

    static IEnumerable<int> Find(byte[] d, byte[] what, int from = 0)
    {
        for (var i = d.AsSpan(from).IndexOf(what); i >= 0;)
        {
            yield return from + i;
            from += i + 1;
            if (from >= d.Length) yield break;
            i = d.AsSpan(from).IndexOf(what);
        }
    }

    static byte[] FStr(string s)
    {
        var b = Encoding.ASCII.GetBytes(s);
        var o = new byte[b.Length + 5];
        BitConverter.GetBytes(b.Length + 1).CopyTo(o, 0);
        b.CopyTo(o, 4);
        return o;
    }

    /// <summary>The current profile's bindings, or null when the file can't be read the expected way.</summary>
    public static (string Profile, List<InputBinding> Bindings)? ReadBindings(string? path = null)
    {
        path ??= BindingsPath;
        byte[] d;
        try { d = File.ReadAllBytes(path); } catch (IOException) { return null; } catch (UnauthorizedAccessException) { return null; }
        var classAt = Find(d, FStr(ProfileClass)).ToList();
        if (classAt.Count == 0) return null;
        // the current profile: the GameplayTag stored before the profiles
        string? current = null;
        foreach (var i in Find(d, Encoding.ASCII.GetBytes(ProfilePrefix)))
        {
            if (i >= classAt[0]) break;
            var r = new Reader(d, i - 4);
            try { current = r.Str(); break; } catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException) { }
        }
        var profiles = new List<(string Id, List<InputBinding> List)>();
        foreach (var at in classAt)
        {
            var r = new Reader(d, at);
            try
            {
                r.Str(); r.Str(); // class, object name
                var n = r.I32();
                if (n is < 0 or > 2000) continue;
                var list = new List<InputBinding>();
                for (var k = 0; k < n; k++)
                {
                    var action = r.Str(); var key = r.Str(); var cls = r.Str(); var dev = r.Str();
                    var type = r.U8(); r.I32(); r.U8();
                    list.Add(new InputBinding(action, key, cls, dev, type));
                }
                profiles.Add((r.Str(), list));
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException) { }
        }
        if (profiles.Count == 0) return null;
        var pick = profiles.FirstOrDefault(p => current != null && p.Id.Equals(current, StringComparison.OrdinalIgnoreCase));
        if (pick.List == null) pick = profiles.OrderByDescending(p => p.List.Count).First();
        return (pick.Id.StartsWith(ProfilePrefix, StringComparison.Ordinal) ? pick.Id[ProfilePrefix.Length..] : pick.Id, pick.List);
    }

    /// <summary>DISettings (the wheel's settings), in the game's field order: f = float, b = bool (4 bytes).</summary>
    public static readonly (string Name, char Type)[] WheelFields =
    [
        ("SteerLock", 'f'), ("SteerLinearity", 'f'), ("bUseSteerSoftLock", 'b'), ("bInvertSteerAxis", 'b'), ("SteerOffset", 'f'),
        ("GasDeadzoneLow", 'f'), ("GasDeadzoneHigh", 'f'), ("bInvertGasAxis", 'b'), ("GasOffset", 'f'),
        ("BrakeDeadzoneLow", 'f'), ("BrakeDeadzoneHigh", 'f'), ("BrakeGamma", 'f'), ("bInvertBrakeAxis", 'b'), ("BrakeOffset", 'f'),
        ("ClutchDeadzoneLow", 'f'), ("ClutchDeadzoneHigh", 'f'), ("bInvertClutchAxis", 'b'), ("ClutchOffset", 'f'),
        ("GearshiftDebounceMs", 'f'),
        ("HandbrakeDeadzoneLow", 'f'), ("HandbrakeDeadzoneHigh", 'f'), ("bInvertHandbrakeAxis", 'b'), ("HandbrakeOffset", 'f'),
        ("ForceFeedbackGain", 'f'), ("DamperGain", 'f'), ("DamperEffectMinimum", 'f'), ("MinimumForceFeedback", 'f'),
        ("ForceFeedbackSpeedThreshold", 'f'), ("ExtraFeaturesUpdateInterval", 'f'), ("ForceFeedbackAudioGain", 'f'),
    ];

    /// <summary>
    /// The wheel settings in PlayerDataSaveSlot.sav: GameOptions starts with the language, then video, audio, driving
    /// aids and co-driver (two names and a flag); Controller follows with DISettings. Found as the first place after the
    /// language where two names, a 0/1 flag and a decodable DISettings follow each other (every bool 0 or 1, the
    /// steering lock 40–2000°). Null when no such place is found.
    /// </summary>
    public static List<(string Name, string Value)>? ReadWheelSettings(string? path = null)
    {
        path ??= PlayerSave.DefaultPath;
        byte[] d;
        try { d = File.ReadAllBytes(path); } catch (IOException) { return null; } catch (UnauthorizedAccessException) { return null; }
        var key = Find(d, FStr("PlayerSaveGameData")).FirstOrDefault(-1);
        if (key < 0) return null;
        var start = key + 4 + "PlayerSaveGameData".Length + 1 + 4; // the key, then the payload size
        var end = Math.Min(d.Length, start + 1024);
        for (var p = start; p < end - 8; p++)
        {
            var r = new Reader(d, p);
            try
            {
                var a = r.Str(); var b = r.Str();
                if (a.Length is < 2 or > 64 || b.Length is < 2 or > 64 || !a.All(IsNameChar) || !b.All(IsNameChar)) continue;
                var flag = r.I32();
                if (flag is not (0 or 1)) continue;
                var values = new List<(string, string)>();
                var ok = true;
                foreach (var (name, type) in WheelFields)
                {
                    if (type == 'b')
                    {
                        var v = r.I32();
                        if (v is not (0 or 1)) { ok = false; break; }
                        values.Add((name, v == 1 ? "on" : "off"));
                    }
                    else
                    {
                        var f = r.F32();
                        if (float.IsNaN(f) || float.IsInfinity(f) || Math.Abs(f) > 1e6) { ok = false; break; }
                        values.Add((name, f.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)));
                    }
                }
                if (!ok) continue;
                var lockDeg = BitConverter.ToSingle(d, p + 4 + a.Length + 1 + 4 + b.Length + 1 + 4);
                if (lockDeg is < 40 or > 2000) continue;
                return values;
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException) { }
        }
        return null;
    }

    static bool IsNameChar(char c) => c is >= ' ' and < (char)127;
}

/// <summary>
/// Your control profiles: copies of the game's input files (bindings and input presets, not the player save) kept by
/// the launcher, to switch between wheel and pad setups. Saved and restored only while the game is closed; a restore
/// first keeps the files it replaces (.launcher-before-restore), and the very first one the player's own files for good
/// (.launcher-original).
/// </summary>
public static class InputProfiles
{
    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher", "input_profiles");

    /// <summary>The game's input files: the bindings file and its InputPreset*.sav presets.</summary>
    public static List<string> GameFiles(string? saveDir = null)
    {
        saveDir ??= InputSaves.Dir;
        var list = new List<string>();
        var b = Path.Combine(saveDir, "EnhancedInputUserSettings.sav");
        if (File.Exists(b)) list.Add(b);
        if (Directory.Exists(saveDir)) list.AddRange(Directory.EnumerateFiles(saveDir, "InputPreset*.sav").OrderBy(f => f));
        return list;
    }

    public static List<(string Name, DateTime Saved, int Files)> List(string? dir = null)
    {
        dir ??= Dir;
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateDirectories(dir)
            .Select(d => (Path.GetFileName(d), Directory.GetLastWriteTime(d), Directory.EnumerateFiles(d, "*.sav").Count()))
            .Where(p => p.Item3 > 0).OrderBy(p => p.Item1, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static string? CleanName(string name)
    {
        var n = new string((name ?? "").Trim().Where(c => !FileNames.Invalid.Contains(c)).ToArray()).Trim('.', ' ');
        return n.Length is 0 or > 60 ? null : n;
    }

    /// <summary>Copies the game's input files into a profile (replacing a profile of the same name).</summary>
    public static string? Save(string name, string? saveDir = null, string? dir = null)
    {
        if (GameProcess.IsRunning()) return L.T("Close the game first: it writes these files when it quits.");
        var n = CleanName(name);
        if (n == null) return L.T("Give the profile a name.");
        var files = GameFiles(saveDir);
        if (files.Count == 0) return L.T("The game has no input files yet (change a control in the game once).");
        var target = Path.Combine(dir ?? Dir, n);
        var tmp = target + ".tmp";
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        Directory.CreateDirectory(tmp);
        foreach (var f in files) File.Copy(f, Path.Combine(tmp, Path.GetFileName(f)));
        if (Directory.Exists(target)) Directory.Delete(target, true);
        Directory.Move(tmp, target);
        return null;
    }

    /// <summary>Puts a profile's files back in the game's save folder. The game's input files not in the profile are
    /// left alone; every file replaced is kept as &lt;file&gt;.launcher-before-restore first.</summary>
    public static string? Restore(string name, string? saveDir = null, string? dir = null)
    {
        if (GameProcess.IsRunning()) return L.T("Close the game first: it writes these files when it quits.");
        saveDir ??= InputSaves.Dir;
        var src = Path.Combine(dir ?? Dir, name);
        if (!Directory.Exists(src)) return L.T("That profile is gone.");
        var files = Directory.EnumerateFiles(src, "*.sav").ToList();
        if (files.Count == 0) return L.T("That profile is empty.");
        Directory.CreateDirectory(saveDir);
        foreach (var f in files)
        {
            var to = Path.Combine(saveDir, Path.GetFileName(f));
            if (File.Exists(to))
            {
                // the bindings from before any restore: kept once, as the next restore replaces .launcher-before-restore
                // (one left by an older launcher is the oldest there is)
                var first = to + ".launcher-original";
                if (!File.Exists(first)) File.Copy(File.Exists(to + ".launcher-before-restore") ? to + ".launcher-before-restore" : to, first);
                File.Copy(to, to + ".launcher-before-restore", true);
            }
            File.Copy(f, to + ".launcher-tmp", true);
            File.Move(to + ".launcher-tmp", to, true);
        }
        return null;
    }

    public static void Delete(string name, string? dir = null)
    {
        var p = Path.Combine(dir ?? Dir, name);
        if (Directory.Exists(p)) Directory.Delete(p, true);
    }
}
