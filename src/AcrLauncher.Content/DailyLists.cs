using AcrLauncher.Core;

namespace AcrLauncher.Content;

/// <summary>After the launcher's merge: ACR Daily makes its own lists, which the game takes, right for the mods there now.</summary>
public static class DailyLists
{
    /// <summary>
    /// Asks ACR Daily and waits. When it can't make its stage list and none is left, the tables are merged once more, with
    /// every stage in the launcher's own (<see cref="AcrDaily.ListsFailed"/>), so that the game still lists them all.
    /// </summary>
    /// <param name="merge">the merge; null when it can't be made (no mappings).</param>
    /// <returns>Busy: ACR Daily is at something else, its lists may be out of date. Again: the second merge, if one was made.</returns>
    public static async Task<(bool Busy, TableMerge.Report? Again)> UpdateAsync(GameInstall game, Func<Task<TableMerge.Report>>? merge, CancellationToken ct)
    {
        if (AcrDaily.Find() is not { } app) return (false, null);
        var answer = await AcrDaily.RebuildAsync(app, ct);
        if (answer == AcrDaily.Answer.Busy) return (true, null);
        if (answer == AcrDaily.Answer.GameOpen) return (false, null); // asked again before the next start
        AcrDaily.Record(game, app, answer);
        if (merge == null || !AcrDaily.ListsFailed(game) || !TableMods.Check(game, ModScanner.ScanAll(game)).NeedsMerge) return (false, null);
        var again = await merge();
        if (again.Ok) AcrDaily.Record(game, app, answer); // the mods folder as it is now: not asked again until something changes
        return (false, again);
    }
}
