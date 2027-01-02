namespace AcrLauncher.Core;

/// <summary>
/// Which livery folders a mod library download put in the game, so that the library knows when the player deleted them
/// (a car or a stage is known by its paks; the list says nothing of the kind for a livery). Each one is kept as
/// "car/name", or "name" alone when the file doesn't say for sure which car it is for.
/// </summary>
public static class LibraryLiveries
{
    /// <summary>The liveries a downloaded file holds; null when it can't be read or holds none.</summary>
    public static List<string>? In(string file, IReadOnlyList<string>? cars = null)
    {
        try
        {
            var all = ModInstaller.Plan(file, null, liveryCars: cars).Items.Where(i => i.Kind == InstallKind.Livery)
                .Select(i => i.Car != null && !i.CarGuessed ? i.Car + "/" + i.Name : i.Name).ToList();
            return all.Count > 0 ? all : null;
        }
        catch (Exception) { return null; } // broken, or gone meanwhile
    }

    /// <summary>One of them is still there, switched on or off. True as well when the game's liveries folder isn't there at all
    /// (a drive or OneDrive out of reach): nothing was deleted then as far as anyone can tell.</summary>
    public static bool AnyThere(IEnumerable<string> liveries, string? root = null)
    {
        root ??= Liveries.Root;
        try
        {
            if (!Directory.Exists(root)) return true;
            return liveries.Any(l =>
            {
                var i = l.IndexOf('/');
                var name = l[(i + 1)..];
                return (i > 0 ? [l[..i]] : Liveries.Cars(root)).Any(car =>
                    Directory.Exists(Path.Combine(root, car, name)) || Directory.Exists(Path.Combine(root, car, "_" + name)));
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }
}
