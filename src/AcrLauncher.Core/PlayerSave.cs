using System.Text;

namespace AcrLauncher.Core;

/// <summary>Medal as the game stores it (EMedalType: Gold = 1, Silver = 2, Bronze = 3).</summary>
public enum Medal { None = 0, Gold = 1, Silver = 2, Bronze = 3 }

/// <summary>A challenge result from the save: best time (time attack) or best position (stage vs. AI).</summary>
public sealed record ChallengeResult(string Id, Medal Medal, double? Seconds, int? Position, DateTime? When);

/// <summary>One run on the game's personal leaderboard of a stage (FLocalLeaderboardEntry): stage time and penalty
/// in milliseconds, sector times, the weather it was driven in ("EWeatherType::WT_CLEAR").</summary>
public sealed record LocalTime(string Stage, string Car, string CarClass, string Weather, int TimeMs, int PenaltyMs,
    IReadOnlyList<int> SectorsMs, DateTime? When);

public sealed record CrewMember(string First, string Last, string? Country)
{
    public string Name => $"{First} {Last}".Trim();
}

/// <summary>
/// Read-only view of ACR's PlayerDataSaveSlot.sav (%LOCALAPPDATA%\acr\Saved\SaveGames). The file is the game's
/// own binary archive; only the parts with a recognisable layout are read: the challenge results
/// (event id, medal, a tagged RaceEventChallengeResultData{Time|Position} struct, date) and the crew names.
/// Only read here, sharing the file with the game; the one thing the launcher writes in it is <see cref="LastCar"/>.
/// </summary>
public sealed class PlayerSave
{
    public Dictionary<string, ChallengeResult> Results { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Personal leaderboards: stage variant row → its runs, best first.</summary>
    public Dictionary<string, List<LocalTime>> Leaderboards { get; } = new(StringComparer.OrdinalIgnoreCase);
    public CrewMember? Driver { get; private set; }
    public CrewMember? CoDriver { get; private set; }
    public string? FilePath { get; private set; }
    public DateTime WrittenUtc { get; private set; }

    public static string DefaultPath =>
#if DEBUG
        Environment.GetEnvironmentVariable("ACRL_PLAYER_SAVE") is { Length: > 0 } test ? test : // a copy, to try things on
#endif
        Path.Combine(GameFolders.LocalAppData, "acr", "Saved", "SaveGames", "PlayerDataSaveSlot.sav");

    public static PlayerSave? TryLoad(string? path, out string? error)
    {
        path ??= DefaultPath;
        error = null;
        try
        {
            if (!File.Exists(path)) { error = "No save yet (" + path + ")."; return null; }
            byte[] data;
            // The game may hold the file open: share everything, read a snapshot.
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                data = new byte[fs.Length];
                fs.ReadExactly(data);
            }
            var s = Parse(data);
            s.FilePath = path;
            s.WrittenUtc = File.GetLastWriteTimeUtc(path);
            return s;
        }
        catch (Exception ex) { error = ex.Message; return null; }
    }

    static readonly byte[] ScriptAcr = [0x0C, 0, 0, 0, .. "/Script/acr"u8, 0];
    static readonly byte[] NoneTag = [0x05, 0, 0, 0, .. "None"u8, 0];

    public static PlayerSave Parse(byte[] d)
    {
        if (d.Length < 4 || d[0] != 'G' || d[1] != 'V' || d[2] != 'A' || d[3] != 'S')
            throw new InvalidDataException("not an Unreal save (no GVAS header)");
        var s = new PlayerSave();
        ReadResults(d, s);
        ReadCrew(d, s);
        ReadLeaderboards(d, s);
        return s;
    }

    /// <summary>
    /// LocalLeaderboardsData: [i32 stage count] then per stage [FString variant row][i32 run count] and per run
    /// [FString car][FString class][FString weather][i32 time ms][i32 penalty ms][i32 n][n × i32 sector ms][i64 date ticks].
    /// Found as the first spot where a whole map with that layout reads (the weather names "EWeatherType::…" anchor it).
    /// </summary>
    static void ReadLeaderboards(byte[] d, PlayerSave s)
    {
        var anchor = IndexOf(d, "EWeatherType::"u8.ToArray(), 0);
        if (anchor < 0) return;
        // The map starts before the first run: search back a little for a count whose map parses to the end.
        for (var start = anchor - 4; start >= Math.Max(0, anchor - 1024); start--)
        {
            var p = start;
            if (!TryLeaderboards(d, ref p, out var boards)) continue;
            foreach (var (stage, runs) in boards) s.Leaderboards[stage] = runs.OrderBy(r => r.TimeMs).ToList();
            return;
        }
    }

    static bool TryLeaderboards(byte[] d, ref int p, out List<(string, List<LocalTime>)> boards)
    {
        boards = [];
        if (!TryI32(d, ref p, out var n) || n < 1 || n > 2000) return false;
        for (var i = 0; i < n; i++)
        {
            if (!TryFString(d, ref p, out var stage) || stage.Length == 0 || !stage.All(char.IsAsciiLetterOrDigit)) return false;
            if (!TryI32(d, ref p, out var m) || m < 0 || m > 10000) return false;
            var runs = new List<LocalTime>();
            for (var j = 0; j < m; j++)
            {
                if (!TryFString(d, ref p, out var car) || !TryFString(d, ref p, out var cls) ||
                    !TryFString(d, ref p, out var weather) || !weather.StartsWith("EWeatherType::")) return false;
                if (!TryI32(d, ref p, out var time) || !TryI32(d, ref p, out var pen) || !TryI32(d, ref p, out var ns) ||
                    time < 0 || pen < 0 || ns < 0 || ns > 256) return false;
                var sectors = new List<int>();
                for (var k = 0; k < ns; k++) { if (!TryI32(d, ref p, out var sec)) return false; sectors.Add(sec); }
                if (p + 8 > d.Length) return false;
                var ticks = BitConverter.ToInt64(d, p); p += 8;
                DateTime? when = ticks > new DateTime(2000, 1, 1).Ticks && ticks < new DateTime(2200, 1, 1).Ticks ? new DateTime(ticks) : null;
                runs.Add(new LocalTime(stage, car, cls, weather, time, pen, sectors, when));
            }
            boards.Add((stage, runs));
        }
        return true;
    }

    static bool TryI32(byte[] d, ref int p, out int v)
    {
        v = 0;
        if (p + 4 > d.Length) return false;
        v = BitConverter.ToInt32(d, p); p += 4;
        return true;
    }

    static void ReadResults(byte[] d, PlayerSave s)
    {
        for (var m = IndexOf(d, ScriptAcr, 0); m >= 0; m = IndexOf(d, ScriptAcr, m + 1))
        {
            // [FString id][u8 medal][FString "/Script/acr"][FString struct][tagged properties…"None"][i64 date ticks]
            if (m < 8) continue;
            var medal = d[m - 1];
            if (medal > 3 || d[m - 2] != 0) continue;
            var start = m - 3;
            while (start > 4 && d[start - 1] >= 0x20 && d[start - 1] < 0x7F) start--;
            var idLen = m - 2 - start;
            if (idLen <= 0 || BitConverter.ToInt32(d, start - 4) != idLen + 1) continue;
            var id = Encoding.ASCII.GetString(d, start, idLen);

            var p = m + ScriptAcr.Length;
            if (!TryFString(d, ref p, out var structName) || !structName.StartsWith("RaceEventChallengeResultData")) continue;
            var none = IndexOf(d, NoneTag, p);
            if (none < 0 || none - p > 200) continue;
            double? secs = null; int? pos = null;
            if (structName.EndsWith("Time")) secs = Math.Round(BitConverter.ToSingle(d, none - 4), 3);
            else if (structName.EndsWith("Position")) pos = BitConverter.ToInt32(d, none - 4);
            DateTime? when = null;
            var after = none + NoneTag.Length;
            if (after + 8 <= d.Length)
            {
                var ticks = BitConverter.ToInt64(d, after);
                if (ticks > new DateTime(2000, 1, 1).Ticks && ticks < new DateTime(2200, 1, 1).Ticks) when = new DateTime(ticks);
            }
            s.Results[id] = new ChallengeResult(id, (Medal)medal, secs, pos, when);
        }
    }

    /// <summary>Crew: four entries "[FString 32-hex id][FString name]", last names followed by the nationality.</summary>
    static void ReadCrew(byte[] d, PlayerSave s)
    {
        var entries = new List<(string name, string? country)>();
        for (var i = 0; i + 4 + 33 < d.Length; i++)
        {
            if (d[i] != 0x21 || d[i + 1] != 0 || d[i + 2] != 0 || d[i + 3] != 0 || d[i + 4 + 32] != 0) continue;
            var hex = true;
            for (var k = 0; k < 32 && hex; k++) hex = Uri.IsHexDigit((char)d[i + 4 + k]);
            if (!hex) continue;
            var p = i + 4 + 33;
            if (!TryFString(d, ref p, out var name) || name.Length == 0) continue;
            var q = p;
            string? country = TryFString(d, ref q, out var c) && c.Length > 1 && c.All(ch => char.IsLetter(ch) || ch == ' ') ? c : null;
            entries.Add((name, country));
            i = p - 1;
        }
        if (entries.Count < 4) return;
        var e = entries.Skip(entries.Count - 4).ToList();
        s.Driver = new CrewMember(e[0].name, e[1].name, e[1].country);
        s.CoDriver = new CrewMember(e[2].name, e[3].name, e[3].country);
    }

    /// <summary>Unreal FString: int32 length (negative = UTF-16) including the terminator.</summary>
    static bool TryFString(byte[] d, ref int p, out string value)
    {
        value = "";
        if (p + 4 > d.Length) return false;
        var n = BitConverter.ToInt32(d, p);
        if (n == 0 || n > 512 || n < -512) return false;
        if (n > 0)
        {
            if (p + 4 + n > d.Length || d[p + 4 + n - 1] != 0) return false;
            value = Encoding.UTF8.GetString(d, p + 4, n - 1);
            p += 4 + n;
        }
        else
        {
            var bytes = -n * 2;
            if (p + 4 + bytes > d.Length) return false;
            value = Encoding.Unicode.GetString(d, p + 4, bytes - 2);
            p += 4 + bytes;
        }
        return value.All(ch => !char.IsControl(ch));
    }

    static int IndexOf(byte[] d, byte[] pat, int from) =>
        from >= d.Length ? -1 : d.AsSpan(from).IndexOf(pat) is var i and >= 0 ? i + from : -1;
}
