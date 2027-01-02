namespace AcrLauncher.Core;

/// <summary>
/// Which sound banks in acr\Content\FMod\Desktop are the game's own. Mods put theirs in the same folders
/// (EngExh\General holds both), so the folder doesn't tell; the list of loose files the game ships with does
/// (Manifest_NonUFSFiles_Win64.txt in the game's folder, updated by Steam with the game, the same under Proton).
/// </summary>
public sealed class GameBanks
{
    public const string ListName = "Manifest_NonUFSFiles_Win64.txt";
    const string Prefix = "acr/Content/FMod/Desktop/";
    readonly HashSet<string> _own;

    GameBanks(HashSet<string> own) => _own = own;

    public static GameBanks Read(GameInstall game)
    {
        var own = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            // one file a line: its path, a tab, its date
            foreach (var line in File.ReadLines(Path.Combine(game.Root, ListName)))
            {
                var path = line.Split('\t')[0].Trim().Replace('\\', '/');
                if (path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && path.EndsWith(".bank", StringComparison.OrdinalIgnoreCase))
                    own.Add(path[Prefix.Length..]);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { own.Clear(); } // half a list is none
        return new GameBanks(own);
    }

    /// <param name="bank">its path in FMod\Desktop, with "/".</param>
    /// <returns>null when it can't be told: no list, or one that names no bank in this bank's top folder.</returns>
    public bool? IsGames(string bank)
    {
        if (_own.Contains(bank)) return true;
        var top = bank[..(bank.IndexOf('/') + 1)];
        return top.Length > 0 && _own.Any(o => o.StartsWith(top, StringComparison.OrdinalIgnoreCase)) ? false : null;
    }
}
