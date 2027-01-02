using System.Text.RegularExpressions;

namespace AcrLauncher.Core;

/// <summary>How a UE4SS mod's keys live alongside the probe hub's cycle (the "# kind:" line of its keys.txt).</summary>
public enum KeysKind
{
    /// <summary>Always on (most mods).</summary>
    Plain,
    /// <summary>The probe hub itself: always on, and its keys switch the probes.</summary>
    Core,
    /// <summary>A probe of the hub's cycle: acts only while the hub has it active.</summary>
    Hub,
    /// <summary>Always on, but keeps quiet on a key the hub's active probe uses (FreeCam).</summary>
    Yields,
}

/// <summary>One key with its modifiers, in UE4SS names ("F7" with "CONTROL"), or a wheel button by the game's name for it.</summary>
public sealed record KeyCombo(string Key, IReadOnlyList<string> Mods)
{
    /// <summary>Modifiers sorted, then the key: "CONTROL+SHIFT+F7" (the same string the mods' AcrKeys block builds).</summary>
    public string Canon => string.Join("+", Mods.Order(StringComparer.Ordinal).Append(Key));

    /// <summary>As shown to the player: "Ctrl+Num 7".</summary>
    public string Pretty => string.Join("+", Mods.Order(StringComparer.Ordinal).Select(Ue4ssKeys.PrettyName).Append(Ue4ssKeys.PrettyName(Key)));

    /// <summary>A button of a wheel or another game controller (<see cref="Ue4ssKeys.WheelKey"/>).</summary>
    public bool IsWheel => Ue4ssKeys.WheelButton(Key) != null;

    public override string ToString() => string.Join("+", Mods.Append(Key));
}

/// <summary>An action of a mod: its id, what it does, the mod's default keys and the player's (null = default).</summary>
public sealed class KeyAction
{
    public required string Id { get; init; }
    public required string Description { get; init; }
    public required string Default { get; init; }
    /// <summary>The player's keys from keys-user.txt (as written there); null = the default.</summary>
    public string? User { get; set; }

    /// <summary>The mod reads wheel buttons too (its keys.txt says "# wheel: yes").</summary>
    public bool Wheel { get; init; }

    /// <summary>The keys in use: the player's when they read, else the default (as the mod does it).</summary>
    public IReadOnlyList<KeyCombo> Combos => (User != null ? Ue4ssKeys.Parse(User, Wheel) : null) ?? Ue4ssKeys.Parse(Default) ?? [];
    public bool IsDefault => User == null || Ue4ssKeys.SameKeys(User, Default, Wheel);
    public string Pretty => Ue4ssKeys.Pretty(Combos);
}

/// <summary>A UE4SS mod's keys: keys.txt (written by the mod, read only here) and keys-user.txt (the player's, written here).</summary>
public sealed class ModKeys
{
    public const string KeysFile = "keys.txt", UserFile = "keys-user.txt";

    public required string Mod { get; init; }
    public required string Directory { get; init; }
    public KeysKind Kind { get; init; }
    /// <summary>Its actions can sit on wheel buttons ("# wheel: yes"); any other mod would throw such a name out.</summary>
    public bool Wheel { get; init; }
    public List<KeyAction> Actions { get; } = [];

    /// <summary>The mod's keys, or null when it has no keys.txt (it can't be remapped).</summary>
    public static ModKeys? Load(string modDir, string modName)
    {
        var path = Path.Combine(modDir, KeysFile);
        if (!File.Exists(path)) return null;
        var kind = KeysKind.Plain;
        var wheel = false;
        var actions = new List<KeyAction>();
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('#'))
            {
                var c = line.TrimStart('#').Trim();
                if (c.StartsWith("wheel:", StringComparison.OrdinalIgnoreCase)) wheel = c[6..].Trim().Equals("yes", StringComparison.OrdinalIgnoreCase);
                if (c.StartsWith("kind:", StringComparison.OrdinalIgnoreCase))
                    kind = c[5..].Trim().ToLowerInvariant() switch
                    {
                        "core" => KeysKind.Core, "hub" => KeysKind.Hub, "yields" => KeysKind.Yields, _ => KeysKind.Plain,
                    };
                continue;
            }
            var parts = line.Split('|', 3);
            if (parts.Length < 2 || parts[0].Trim().Length == 0) continue;
            actions.Add(new KeyAction
            {
                Id = parts[0].Trim(), Default = parts[1].Trim(), Description = parts.Length > 2 ? parts[2].Trim() : "",
                Wheel = wheel,
            });
        }
        var keys = new ModKeys { Mod = modName, Directory = modDir, Kind = kind, Wheel = wheel };
        keys.Actions.AddRange(actions);
        var user = Path.Combine(modDir, UserFile);
        if (File.Exists(user))
            foreach (var raw in File.ReadAllLines(user))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var a = keys.Actions.FirstOrDefault(x => x.Id.Equals(line[..eq].Trim(), StringComparison.Ordinal));
                if (a != null) a.User = line[(eq + 1)..].Trim();
            }
        return keys;
    }

    /// <summary>Writes keys-user.txt with the actions the player changed (none changed: the file is removed). The mod reads
    /// it at the next game start.</summary>
    public void SaveUser()
    {
        var path = Path.Combine(Directory, UserFile);
        var changed = Actions.Where(a => !a.IsDefault).ToList();
        if (changed.Count == 0) { if (File.Exists(path)) File.Delete(path); return; }
        var lines = new List<string>
        {
            $"# {Mod}: your keys, written by the ACR Launcher (read by the mod at game start). id = keys",
            "# Keys: UE4SS names, modifiers CONTROL / SHIFT / ALT joined with +, several keys split by \",\", NONE = no key.",
        };
        lines.AddRange(changed.Select(a => $"{a.Id} = {a.User}"));
        var tmp = path + ".tmp";
        File.WriteAllLines(tmp, lines);
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>A clash between a key of the mod being edited and another key in use.</summary>
/// <param name="ActionId">The edited mod's action.</param>
/// <param name="Combo">The key that clashes.</param>
/// <param name="With">What else uses it ("AcrSoundMixer: Next sound group", "Steam", "Quick launch restart").</param>
/// <param name="WarningOnly">True when both can live with it (two hub probes, a mod that yields, Steam's screenshot key).</param>
public sealed record KeyClash(string ActionId, KeyCombo Combo, string With, KeyClashReason Reason)
{
    public bool WarningOnly => Reason is KeyClashReason.BothHubProbes or KeyClashReason.Yields or KeyClashReason.Steam;
}

public enum KeyClashReason { SameMod, OtherMod, BothHubProbes, Yields, Hub, Steam, QuickLaunchRestart }

public static class Ue4ssKeys
{
    /// <summary>Key names UE4SS knows (its Key table, read from UE4SS.dll), plus SHIFT / CONTROL / ALT alone (the mods bind
    /// those by Windows key code, since UE4SS has them only as modifiers).</summary>
    public static readonly HashSet<string> Names = new(StringComparer.Ordinal)
    {
        "BACKSPACE", "TAB", "CLEAR", "RETURN", "PAUSE", "CAPS_LOCK", "ESCAPE", "SPACE", "PAGE_UP", "PAGE_DOWN", "END", "HOME",
        "LEFT_ARROW", "UP_ARROW", "RIGHT_ARROW", "DOWN_ARROW", "SELECT", "PRINT", "EXECUTE", "PRINT_SCREEN", "INS", "DEL", "HELP",
        "ZERO", "ONE", "TWO", "THREE", "FOUR", "FIVE", "SIX", "SEVEN", "EIGHT", "NINE",
        "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M", "N", "O", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z",
        "LEFT_WIN", "RIGHT_WIN", "APPS", "SLEEP",
        "NUM_ZERO", "NUM_ONE", "NUM_TWO", "NUM_THREE", "NUM_FOUR", "NUM_FIVE", "NUM_SIX", "NUM_SEVEN", "NUM_EIGHT", "NUM_NINE",
        "MULTIPLY", "ADD", "SEPARATOR", "SUBTRACT", "DECIMAL", "DIVIDE",
        "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
        "F13", "F14", "F15", "F16", "F17", "F18", "F19", "F20", "F21", "F22", "F23", "F24",
        "NUM_LOCK", "SCROLL_LOCK",
        "OEM_ONE", "OEM_PLUS", "OEM_COMMA", "OEM_MINUS", "OEM_PERIOD", "OEM_TWO", "OEM_THREE", "OEM_FOUR", "OEM_FIVE", "OEM_SIX",
        "OEM_SEVEN", "OEM_EIGHT", "OEM_102",
        "SHIFT", "CONTROL", "ALT",
    };

    public static readonly string[] Modifiers = ["CONTROL", "SHIFT", "ALT"];

    static readonly Dictionary<string, string> PrettyNames = new(StringComparer.Ordinal)
    {
        ["CONTROL"] = "Ctrl", ["SHIFT"] = "Shift", ["ALT"] = "Alt", ["LEFT_ARROW"] = "Left", ["RIGHT_ARROW"] = "Right",
        ["UP_ARROW"] = "Up", ["DOWN_ARROW"] = "Down", ["PAGE_UP"] = "PgUp", ["PAGE_DOWN"] = "PgDn", ["ADD"] = "Num +",
        ["SUBTRACT"] = "Num -", ["MULTIPLY"] = "Num *", ["DIVIDE"] = "Num /", ["DECIMAL"] = "Num .", ["HOME"] = "Home",
        ["END"] = "End", ["INS"] = "Ins", ["DEL"] = "Del", ["SPACE"] = "Space", ["RETURN"] = "Enter", ["ESCAPE"] = "Esc",
        ["BACKSPACE"] = "Backspace", ["TAB"] = "Tab", ["ZERO"] = "0", ["ONE"] = "1", ["TWO"] = "2", ["THREE"] = "3",
        ["FOUR"] = "4", ["FIVE"] = "5", ["SIX"] = "6", ["SEVEN"] = "7", ["EIGHT"] = "8", ["NINE"] = "9",
        ["NUM_ZERO"] = "Num 0", ["NUM_ONE"] = "Num 1", ["NUM_TWO"] = "Num 2", ["NUM_THREE"] = "Num 3", ["NUM_FOUR"] = "Num 4",
        ["NUM_FIVE"] = "Num 5", ["NUM_SIX"] = "Num 6", ["NUM_SEVEN"] = "Num 7", ["NUM_EIGHT"] = "Num 8", ["NUM_NINE"] = "Num 9",
        ["OEM_PLUS"] = "=", ["OEM_MINUS"] = "-", ["OEM_COMMA"] = ",", ["OEM_PERIOD"] = ".", ["OEM_ONE"] = ";", ["OEM_TWO"] = "/",
        ["OEM_THREE"] = "`", ["OEM_FOUR"] = "[", ["OEM_FIVE"] = "\\", ["OEM_SIX"] = "]", ["OEM_SEVEN"] = "'",
        ["PRINT_SCREEN"] = "PrtSc", ["CAPS_LOCK"] = "Caps Lock", ["NUM_LOCK"] = "Num Lock", ["SCROLL_LOCK"] = "Scroll Lock",
    };

    public static string PrettyName(string name) =>
        PrettyNames.TryGetValue(name, out var p) ? p : WheelButton(name) is { } b ? L.F("Wheel button {0}", b) : name;

    static readonly Regex WheelName = new(@"^GenericUSBController_Button(\d{1,3})_([0-9A-F]{4})_([0-9A-F]{4})$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The game's name for a button of a wheel (or button box, shifter…): its HID button number and the device's
    /// "044F_B66E" (<see cref="HidController.Id"/>).</summary>
    public static string WheelKey(string deviceId, int button) => $"GenericUSBController_Button{button}_{deviceId.ToUpperInvariant()}";

    /// <summary>The button number in such a name; null when it is not one.</summary>
    public static int? WheelButton(string name) => WheelName.Match(name) is { Success: true } m ? int.Parse(m.Groups[1].ValueSpan) : null;

    public static string Pretty(IReadOnlyList<KeyCombo> combos) =>
        combos.Count == 0 ? L.T("no key") : string.Join(" / ", combos.Select(c => c.Pretty));

    /// <summary>"CONTROL+F7, F8" → its keys, as the mods' AcrKeys block reads them; "NONE" → none; null when a name is
    /// not a UE4SS key (the mod then keeps its default).</summary>
    /// <param name="wheel">the mod reads wheel buttons: their names count too (without modifiers).</param>
    public static List<KeyCombo>? Parse(string spec, bool wheel = false)
    {
        spec = spec.Trim();
        if (spec.Equals("NONE", StringComparison.OrdinalIgnoreCase)) return [];
        var list = new List<KeyCombo>();
        foreach (var combo in spec.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (wheel && WheelName.Match(combo.Trim()) is { Success: true } w)
            {
                list.Add(new KeyCombo(WheelKey($"{w.Groups[2].Value}_{w.Groups[3].Value}", int.Parse(w.Groups[1].ValueSpan)), []));
                continue;
            }
            var parts = combo.Split('+', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim().ToUpperInvariant())
                .Where(p => p.Length > 0).ToList();
            if (parts.Count == 0) return null;
            var mods = parts[..^1];
            if (mods.Any(m => !Modifiers.Contains(m)) || mods.Distinct().Count() != mods.Count) return null;
            if (!Names.Contains(parts[^1])) return null;
            list.Add(new KeyCombo(parts[^1], mods));
        }
        return list.Count == 0 ? null : list;
    }

    /// <summary>The keys written back: "CONTROL+F7, F8"; none = "NONE".</summary>
    public static string Spec(IEnumerable<KeyCombo> combos) =>
        combos.Select(c => c.ToString()).ToList() is { Count: > 0 } l ? string.Join(", ", l) : "NONE";

    public static bool SameKeys(string a, string b, bool wheel = false) =>
        Parse(a, wheel) is { } x && Parse(b, wheel) is { } y && x.Select(c => c.Canon).Order().SequenceEqual(y.Select(c => c.Canon).Order());

    /// <summary>
    /// Clashes of <paramref name="mod"/>'s keys: between its own actions, with the other enabled mods' keys, the probe hub's,
    /// Steam's screenshot key (F12) and the quick launch restart key. Two hub probes, or a hub probe and a mod that yields,
    /// only warn: one of them is quiet whenever the other acts.
    /// </summary>
    public static List<KeyClash> Clashes(ModKeys mod, IEnumerable<ModKeys> enabledOthers, KeyCombo? restart = null)
    {
        var clashes = new List<KeyClash>();
        var others = enabledOthers.Where(o => !o.Mod.Equals(mod.Mod, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var a in mod.Actions)
            foreach (var c in a.Combos)
            {
                foreach (var b in mod.Actions.Where(b => b != a && b.Combos.Any(x => x.Canon == c.Canon)))
                    clashes.Add(new KeyClash(a.Id, c, b.Description.Length > 0 ? b.Description : b.Id, KeyClashReason.SameMod));
                foreach (var o in others)
                    foreach (var b in o.Actions.Where(b => b.Combos.Any(x => x.Canon == c.Canon)))
                        clashes.Add(new KeyClash(a.Id, c, $"{o.Mod}: {(b.Description.Length > 0 ? b.Description : b.Id)}", Reason(mod.Kind, o.Kind)));
                if (c.Canon == "F12")
                    clashes.Add(new KeyClash(a.Id, c, "Steam", KeyClashReason.Steam));
                if (restart != null && restart.Canon == c.Canon)
                    clashes.Add(new KeyClash(a.Id, c, L.T("Quick launch restart key"), KeyClashReason.QuickLaunchRestart));
            }
        return clashes;
    }

    static KeyClashReason Reason(KeysKind a, KeysKind b) => (a, b) switch
    {
        (KeysKind.Core, _) or (_, KeysKind.Core) => KeyClashReason.Hub,
        (KeysKind.Hub, KeysKind.Hub) => KeyClashReason.BothHubProbes,
        (KeysKind.Hub, KeysKind.Yields) or (KeysKind.Yields, KeysKind.Hub) => KeyClashReason.Yields,
        _ => KeyClashReason.OtherMod,
    };

    /// <summary>The quick launch restart key from the launcher's settings (a UE4SS key name and its modifiers), if set.</summary>
    public static KeyCombo? RestartCombo(string? key, bool ctrl, bool shift, bool alt)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var mods = new List<string>();
        if (ctrl) mods.Add("CONTROL");
        if (shift) mods.Add("SHIFT");
        if (alt) mods.Add("ALT");
        return new KeyCombo(key.Trim().ToUpperInvariant(), mods);
    }
}
