namespace AcrLauncher.Core;

/// <summary>A livery of your own: a folder the game reads in Documents\My Games\acr\Liveries\&lt;car&gt;.</summary>
/// <param name="Name">the folder's name, without the "_" that switches it off.</param>
public sealed record UserLivery(string Car, string Name, string Folder, bool Enabled, bool HasIcon, long SizeBytes, DateTime Modified)
{
    public string Icon => Path.Combine(Folder, "icon.png");
}

/// <summary>
/// The game's own custom liveries (acr\Content\LiveryTemplates\README.pdf): one folder per livery under
/// &lt;Documents&gt;\My Games\acr\Liveries\&lt;car&gt;, holding icon.png (48×48), the body_livery_*.dds and
/// window_livery_albedo.dds textures and livery.json. The game makes the car folders on its first start, reads at most
/// 25 liveries per car, skips folders whose name starts with "_" (the launcher's off switch), and only picks up new
/// ones while it is closed.
/// </summary>
public static class Liveries
{
    public const int MaxPerCar = 25;

    /// <summary>The game's own id for a livery of the player's, as its save keeps the pick ("usergen_" + the folder's name).</summary>
    public static string GameRow(UserLivery l) => RowPrefix + l.Name;
    public const string RowPrefix = "usergen_";

    /// <summary>The files the game reads in a livery folder.</summary>
    public static readonly string[] Files =
    [
        "icon.png", "livery.json", "body_livery_albedo.dds", "body_livery_roughness.dds", "body_livery_metallic.dds",
        "body_livery_coat_mask.dds", "window_livery_albedo.dds",
    ];

    public static string Root => Path.Combine(GameFolders.Documents, "My Games", "acr", "Liveries");

    /// <summary>The car folders the game made (its cars' ids, e.g. "AlpineA110").</summary>
    public static List<string> Cars(string? root = null)
    {
        root ??= Root;
        return Directory.Exists(root)
            ? Directory.EnumerateDirectories(root).Select(Path.GetFileName).OfType<string>().OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList()
            : [];
    }

    /// <summary>A folder holding at least one file the game reads as a livery.</summary>
    public static bool IsLiveryFolder(string dir) =>
        Directory.Exists(dir) && Files.Any(f => File.Exists(Path.Combine(dir, f)));

    public static bool IsLiveryFile(string name) => Files.Contains(Path.GetFileName(name), StringComparer.OrdinalIgnoreCase);

    public static List<UserLivery> List(string? root = null)
    {
        root ??= Root;
        var list = new List<UserLivery>();
        foreach (var car in Cars(root))
            foreach (var dir in Directory.EnumerateDirectories(Path.Combine(root, car)))
            {
                var folder = Path.GetFileName(dir);
                var off = folder.StartsWith('_');
                long size = 0;
                DateTime when = Directory.GetLastWriteTime(dir);
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    var fi = new FileInfo(f);
                    size += fi.Length;
                    if (fi.LastWriteTime > when) when = fi.LastWriteTime;
                }
                list.Add(new UserLivery(car, off ? folder[1..] : folder, dir, !off, File.Exists(Path.Combine(dir, "icon.png")), size, when));
            }
        return list;
    }

    /// <summary>A car's folder name as the game spells it ("HyundaiI20NRally2" → "Hyundaii20NRally2"), or null.</summary>
    public static string? MatchCar(string name, IEnumerable<string> cars) =>
        cars.FirstOrDefault(c => c.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Switches a livery on or off (renames its folder with or without a leading "_"); returns the new folder.</summary>
    public static string SetEnabled(UserLivery l, bool enable, Func<bool>? isGameRunning = null)
    {
        if (l.Enabled == enable) return l.Folder;
        if (enable && (isGameRunning ?? GameProcess.IsRunning)())
            throw new ModOperationException("The game only picks up liveries while it is closed: close it first.");
        var parent = Path.GetDirectoryName(l.Folder)!;
        var target = Path.Combine(parent, enable ? l.Name : "_" + l.Name);
        if (Directory.Exists(target)) throw new ModOperationException($"{Path.GetFileName(target)} is already there.");
        if (enable && List(Path.GetDirectoryName(parent)).Count(x => x.Car == l.Car && x.Enabled) >= MaxPerCar)
            throw new ModOperationException($"The game reads at most {MaxPerCar} liveries per car: switch one off first.");
        Directory.Move(l.Folder, target);
        return target;
    }

    /// <summary>Removes a livery (to the Recycle Bin when Windows has one).</summary>
    public static void Delete(UserLivery l)
    {
        if (OperatingSystem.IsWindows())
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(l.Folder, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        else Directory.Delete(l.Folder, true);
    }

    /// <summary>A folder name Windows accepts, from a livery's name.</summary>
    public static string SafeName(string name)
    {
        foreach (var c in FileNames.Invalid) name = name.Replace(c, '_');
        name = name.Trim().TrimEnd('.').TrimStart('_');
        return name.Length == 0 ? "Livery" : name;
    }
}
