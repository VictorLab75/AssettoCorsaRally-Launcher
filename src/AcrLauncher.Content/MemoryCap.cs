namespace AcrLauncher.Content;

/// <summary>
/// Keeps the mod check from taking the whole PC's memory. A package that reads wrong under a layout can ask for arrays
/// of tens of GB (a count read from the wrong bytes): on a PC with that much they were given to it (one stage mod: 31 GB,
/// the launcher up to 99 GB, 2026-12-17), and everything else on the PC went without meanwhile. Under a cap such an
/// array is refused at once, which is the same answer sooner: that layout doesn't read the package.
/// </summary>
public static class MemoryCap
{
    const long Gb = 1L << 30;
    static readonly object Gate = new();
    static int _users;
    /// <summary>The PC's memory, as .NET saw it before any cap.</summary>
    static readonly long Machine = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;

    /// <summary>What reading packages may take: three quarters of the PC's memory, 12 GB at most.</summary>
    static long Limit => Math.Clamp(Machine / 4 * 3, 4 * Gb, 12 * Gb);

    /// <summary>Packages read side by side: one per 6 GB of the cap (a package can take GBs while it's read).</summary>
    public static int Workers => Math.Clamp((int)(Limit / (6 * Gb)), 1, Math.Max(1, Environment.ProcessorCount / 2));

    /// <summary>Caps the process until disposed. What .NET holds already is given back first: a cap under it is refused.</summary>
    public static IDisposable ForReading()
    {
        lock (Gate)
            if (_users++ == 0) { GiveBack(); Set(Limit); }
        return new Release();
    }

    sealed class Release : IDisposable
    {
        int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0) return;
            lock (Gate)
                if (--_users == 0) { GiveBack(); Set(Machine); }
        }
    }

    /// <summary>Whether the cap is in force: .NET then collects by itself before reaching it.</summary>
    public static bool Active { get; private set; }

    static void Set(long bytes)
    {
        try
        {
            AppContext.SetData("GCHeapHardLimit", (ulong)bytes);
            GC.RefreshMemoryLimit();
            Active = bytes < Machine;
        }
        catch (InvalidOperationException) { Active = false; /* refused: goes on without a cap, as before */ }
    }

    /// <summary>Collects now and gives the memory back to Windows: after a load or a check, which leave GBs of garbage
    /// .NET would keep on a PC with memory to spare.</summary>
    public static void GiveBack() => GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
}
