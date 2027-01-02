namespace AcrLauncher.Core;

/// <summary>
/// Names the user gives cars, their liveries, brands, classes, stages, rallies and countries. Only the launcher shows them: the game's
/// and the mods' files are never touched, and everything that talks to the game goes by the table rows, which these are
/// keyed on (<see cref="LauncherSettings.Names"/>). Not keyed on the mod: a renamed or updated mod keeps its names.
/// </summary>
public static class NameEdits
{
    public static string Car(string row) => "car:" + row;
    /// <summary>A livery the game doesn't ship (the player's own, or a mod's): its car's row and its own.</summary>
    public static string Livery(string carRow, string row) => "livery:" + carRow + "/" + row;
    /// <summary>The brand or class of one car only (over <see cref="Brand"/> / <see cref="Class"/>).</summary>
    public static string CarBrand(string row) => "car-brand:" + row;
    public static string CarClass(string row) => "car-class:" + row;
    /// <summary>A brand or class row, for every car that has it.</summary>
    public static string Brand(string row) => "brand:" + row;
    public static string Class(string row) => "class:" + row;
    /// <summary>A stage variant, its main stage, and its rally's name and country (for all the rally's stages).</summary>
    public static string Stage(string row) => "stage:" + row;
    public static string Track(string row) => "track:" + row;
    public static string Rally(string row) => "rally:" + row;
    public static string Country(string row) => "country:" + row;

    public static string Get(IReadOnlyDictionary<string, string> names, string key, string fallback) =>
        names.TryGetValue(key, out var n) && n.Length > 0 ? n : fallback;

    /// <summary>Keeps a typed name; an empty one, or the one shown without it, removes the edit.</summary>
    public static void Set(IDictionary<string, string> names, string key, string? typed, string without)
    {
        var t = (typed ?? "").Trim();
        if (t.Length == 0 || t == without) names.Remove(key); else names[key] = t;
    }

    /// <summary>
    /// Keeps a brand or class typed on one car: for every car of that brand or class (<paramref name="all"/>), or for
    /// this car only. <paramref name="game"/> is the game's name of it.
    /// </summary>
    public static void SetShared(IDictionary<string, string> names, string sharedKey, string ownKey, string? typed, string game, bool all)
    {
        if (all)
        {
            names.Remove(ownKey);
            Set(names, sharedKey, typed, game);
        }
        else Set(names, ownKey, typed, names.TryGetValue(sharedKey, out var s) && s.Length > 0 ? s : game);
    }
}
