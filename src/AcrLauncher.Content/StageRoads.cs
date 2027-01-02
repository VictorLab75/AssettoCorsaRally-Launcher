using AcrLauncher.Core;

namespace AcrLauncher.Content;

/// <summary>The roads of a stage mod's level, for a mod presentation (Mod presentation page).</summary>
public static class StageRoads
{
    /// <summary>Puts the routes of a mod's level in a project: one road and one variant each.</summary>
    /// <param name="group">the mod with those in its folder: a level and what it uses may be in several containers.</param>
    /// <returns>false when the level holds no route that can be measured.</returns>
    public static bool Fill(PresentationProject p, GameInstall game, string usmap, string? oodle, TableMods.LevelMod mod, string level, IEnumerable<PakMod> group, CancellationToken ct)
    {
        if (oodle != null) ContentReader.TryInitOodle(oodle, out _);
        using var levels = new StageLevels(game, usmap, group);
        var read = levels.Read(level, ct);
        if (read.Routes.Count == 0) return false;
        var name = TableMods.StageName(mod.Mod.Id);
        var names = StageEntries.RouteNames(read.Routes.Select(r => r.Key).ToList());
        // the choices made for a route are kept when the mod is read again, or after the road was read from a map
        p.TakeRoutes(read.Routes.Select(r => new StageRoadLine
        {
            Xyz = r.Line.Select(v => Math.Round(v, 2)).ToArray(), Width = r.RoadWidth is { } w ? Math.Round(w, 1) : null, SectorsKm = r.SectorsKm.ToList(),
            Surfaces = r.Surfaces.Select(s => new SurfaceShare { Name = s.Surface, Share = Math.Round(s.Share, 3) }).Where(s => s.Share >= 0.01).ToList(),
        }).ToList(), names, name);
        p.RoadSource = mod.Mod.Name;
        p.RoadInput = "";
        (p.Latitude, p.Longitude) = (read.Latitude, read.Longitude);
        p.RoadNames = [];
        return true;
    }
}
