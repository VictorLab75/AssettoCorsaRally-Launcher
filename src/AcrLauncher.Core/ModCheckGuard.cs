namespace AcrLauncher.Core;

/// <summary>
/// Keeps one mod from closing the launcher again and again (a 19 GB stage took all the memory the mod check may use, at
/// every start). The mod being checked is written down; still there after a crash, that mod isn't checked by itself any
/// more: the launcher leaves it as it is until it changes, the game or the launcher is updated, or the player tries again.
/// </summary>
public static class ModCheckGuard
{
    static string Dir => Path.GetDirectoryName(ModFixes.StatePath)!;
    static string Running => Path.Combine(Dir, "mod_check_running.txt");
    static string Skipped => Path.Combine(Dir, "mod_check_skipped.txt");
    static readonly object Gate = new();

    static string Line(PakMod m, string? build) => $"{UpdateCheck.Current}|{build}|{ModFixes.Fingerprint(m)}|{m.Name}";

    /// <summary>The check of this mod begins.</summary>
    public static void Begin(PakMod m, string? build) => Try(() => { Directory.CreateDirectory(Dir); File.WriteAllText(Running, Line(m, build)); });

    /// <summary>It ended, one way or another: the launcher is still there.</summary>
    public static void End() => Try(() => File.Delete(Running));

    /// <summary>The launcher started. Returns the mod whose check it crashed in last time, from now on left alone.</summary>
    public static string? AtStart(bool crashed)
    {
        string? name = null;
        Try(() =>
        {
            if (!File.Exists(Running)) return;
            var line = File.ReadAllText(Running).Trim();
            File.Delete(Running);
            if (!crashed || line.Split('|', 4) is not [_, _, _, var n]) return;
            File.AppendAllText(Skipped, line + "\n");
            name = n;
        });
        return name;
    }

    /// <summary>This mod took more memory than the check may use: not checked by itself again.</summary>
    public static void LeaveAlone(PakMod m, string? build) => Try(() => { Directory.CreateDirectory(Dir); File.AppendAllText(Skipped, Line(m, build) + "\n"); });

    /// <summary>The player asked for the check: every mod is tried again.</summary>
    public static void TryAgain() => Try(() => File.Delete(Skipped));

    /// <summary>What needs checking, without the mods left alone.</summary>
    public static ModFixes.Status Without(ModFixes.Status st, string? build)
    {
        HashSet<string> left = [];
        Try(() => { if (File.Exists(Skipped)) left = File.ReadAllLines(Skipped).ToHashSet(StringComparer.OrdinalIgnoreCase); });
        if (left.Count == 0 || st.Mods.Count == 0) return st;
        var mods = st.Mods.Where(m => !left.Contains(Line(m, build))).ToList();
        return new(mods.Count > 0 ? ModFixes.Need.Unchecked : st.Stale.Count > 0 ? ModFixes.Need.StaleFix : ModFixes.Need.None, mods, st.Stale);
    }

    static void Try(Action a) { lock (Gate) try { a(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
}
