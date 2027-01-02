namespace AcrLauncher.Setup;

/// <summary>
/// Puts a new version's files in place all together or not at all. They used to be written over the old ones one by one:
/// a setup that stopped at AcrLauncher.exe left the new AcrLauncher.dll beside the old .NET files, and that launcher closed
/// at every start with a MissingMethodException (Discord report 8SS5SM, 2026-12-28).
/// </summary>
static class FileSwap
{
    const string Prefix = ".update-";

    /// <summary>A new folder for the new files, inside the install folder (same drive: each one then only has to be moved).
    /// What an earlier one left is deleted, where Windows lets it go.</summary>
    public static string NewStage(string dir)
    {
        foreach (var left in Directory.EnumerateDirectories(dir, Prefix + "*").ToList()) Delete(left);
        var stage = Path.Combine(dir, Prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        return stage;
    }

    /// <summary>Deletes the stage; a file still in use in it (the old version's, moved there) stays until the next setup.</summary>
    public static void Delete(string stage)
    {
        try { Directory.Delete(stage, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Moves the new files in, and the ones they replace out. When one can't be, everything is put back as it was
    /// and the reason is thrown.</summary>
    /// <param name="waitMs">how long a file held by another program (an antivirus, the launcher just closed) is tried for.</param>
    public static void Apply(string stage, string dir, IReadOnlyList<string> files, int waitMs = 15_000)
    {
        var old = Path.Combine(stage, ".old");
        var done = new List<(string To, string? Kept)>();
        try
        {
            foreach (var rel in files)
            {
                string to = Path.Combine(dir, rel), kept = Path.Combine(old, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                var had = File.Exists(to);
                if (had)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
                    Move(to, kept, waitMs);
                }
                done.Add((to, had ? kept : null));
                Move(Path.Combine(stage, rel), to, waitMs);
            }
        }
        catch
        {
            foreach (var (to, kept) in Enumerable.Reverse(done))
                try
                {
                    if (kept != null) File.Move(kept, to, true);
                    else File.Delete(to);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the others still go back
            throw;
        }
    }

    static void Move(string from, string to, int waitMs)
    {
        for (var until = Environment.TickCount64 + waitMs; ; Thread.Sleep(250))
            try { File.Move(from, to); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && Environment.TickCount64 < until) { }
    }
}
