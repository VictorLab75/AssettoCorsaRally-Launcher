using System.Text;

namespace AcrLauncher.Core;

/// <summary>
/// The car last selected in the game, as PlayerDataSaveSlot.sav keeps it. When its mod is gone, the game's menu has no
/// background and the game can crash: a stock car is put there instead. Nothing else in the save is changed.
/// Layout: a "PlayerSaveGameData" block [i32 size] to the end of the file; in it [FString stage variant row][FString car
/// row][i32 option count] then the weather options in any order (StartingTime
/// or Preset first, seen 2026-12-30). No smaller block holds the car's name.
/// The menu's background shows another record of the same block: the car with the newest date in "last used", [i32 count]
/// then [FString car row][i64 ticks] each, with the same list of the rally locations right behind it (seen in game 2026-12-26:
/// the two named different cars, and the menu showed this one).
/// </summary>
public static class LastCar
{
    /// <summary>What is selected when the last car is gone: the game's own Hyundai i20 N Rally2.</summary>
    public const string Fallback = "Hyundaii20NRally2";

    static readonly byte[] Marker = "PlayerSaveGameData\0"u8.ToArray();
    static readonly byte[] Option = "/Script/acr.WeatherOptions/"u8.ToArray();

    sealed record Spot(string Stage, string Car, int CarAt, int SizeAt);

    /// <summary>The last car's row, or null when the save isn't laid out as known.</summary>
    public static string? Read(byte[] save) => Find(save)?.Car;

    /// <summary>The last car's row in the save on disk; null: no save, or not laid out as known.</summary>
    public static string? Read(string? path = null)
    {
        try { return Read(Bytes(path ?? PlayerSave.DefaultPath)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The car the game's menu shows: the one used last; null when the save has no such list, or not as known.</summary>
    public static string? ReadMenu(byte[] save) => FindUsed(save) is { } u ? u.Newest.Car : null;

    /// <summary>The menu's car in the save on disk.</summary>
    public static string? ReadMenu(string? path = null)
    {
        try { return ReadMenu(Bytes(path ?? PlayerSave.DefaultPath)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The save with another last car, selected and in the menu, everything else byte for byte the same; null when it
    /// can't be done safely.</summary>
    public static byte[]? With(byte[] save, string car) => Selected(save, car) is { } made ? InMenu(made, car) : null;

    /// <summary>The car made the one used last: a date one second after the newest. A save without the list stays as it is.</summary>
    static byte[]? InMenu(byte[] save, string car)
    {
        if (FindUsed(save) is not { } u || u.Newest.Car.Equals(car, StringComparison.OrdinalIgnoreCase)) return save;
        var ticks = BitConverter.GetBytes(u.Newest.Ticks + TimeSpan.TicksPerSecond);
        byte[] made;
        if (u.Cars.FirstOrDefault(c => c.Car.Equals(car, StringComparison.OrdinalIgnoreCase)) is { } there)
        {
            made = (byte[])save.Clone();
            ticks.CopyTo(made, there.TicksAt);
        }
        else // never driven: added at the end of the list
        {
            byte[] entry = [.. BitConverter.GetBytes(car.Length + 1), .. Encoding.ASCII.GetBytes(car), 0, .. ticks];
            made = [.. save.AsSpan(0, u.End), .. entry, .. save.AsSpan(u.End)];
            BitConverter.GetBytes(u.Cars.Count + 1).CopyTo(made, u.At);
            var size = Find(save)!.SizeAt;
            BitConverter.GetBytes(BitConverter.ToInt32(save, size) + entry.Length).CopyTo(made, size);
        }
        return Find(made) is { } s && s.Car == Read(save) && FindUsed(made) is { } n && n.At == u.At
            && n.Newest.Car.Equals(car, StringComparison.OrdinalIgnoreCase) ? made : null;
    }

    static byte[]? Selected(byte[] save, string car)
    {
        if (!IsRow(car) || Find(save) is not { } s) return null;
        var old = 4 + s.Car.Length + 1;
        var grow = car.Length - s.Car.Length;
        byte[] made = [.. save.AsSpan(0, s.CarAt), .. BitConverter.GetBytes(car.Length + 1), .. Encoding.ASCII.GetBytes(car), 0, .. save.AsSpan(s.CarAt + old)];
        BitConverter.GetBytes(BitConverter.ToInt32(save, s.SizeAt) + grow).CopyTo(made, s.SizeAt);
        return Find(made) is { } n && n.Car == car && n.Stage == s.Stage && n.CarAt == s.CarAt ? made : null;
    }

    /// <summary>Writes another last car into the save on disk, the game closed. The first write keeps the original as
    /// ".lastcar.bak"; every write keeps the file it replaces as ".lastcar.prev". False: the save was left alone.</summary>
    public static bool Set(string car, string? path = null)
    {
        path ??= PlayerSave.DefaultPath;
        if (!File.Exists(path)) return false;
        var when = File.GetLastWriteTimeUtc(path);
        if (With(Bytes(path), car) is not { } made) return false;
        var tmp = path + ".lastcar.tmp";
        File.WriteAllBytes(tmp, made);
        if (!File.ReadAllBytes(tmp).AsSpan().SequenceEqual(made) || File.GetLastWriteTimeUtc(path) != when) { File.Delete(tmp); return false; }
        if (!File.Exists(path + ".lastcar.bak")) File.Copy(path, path + ".lastcar.bak");
        File.Copy(path, path + ".lastcar.prev", overwrite: true);
        File.Move(tmp, path, overwrite: true);
        return true;
    }

    /// <summary>Puts <see cref="Fallback"/> (or the first stock car) in the place of a last car the game no longer has, selected or
    /// shown in the menu. When only one of the two is gone, the other takes its place. Returns the car that was there, or null:
    /// nothing to do, or the save was left alone.</summary>
    /// <param name="stock">the game's own cars; <paramref name="mods"/>: those of the switched-on mods.</param>
    public static string? Repair(IReadOnlyCollection<string> stock, IEnumerable<string> mods, string? path = null)
    {
        if (stock.Count == 0 || Read(path) is not { } last) return null; // the cars aren't known: no guess
        var there = stock.Concat(mods).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var menu = ReadMenu(path) ?? last;
        var (lastThere, menuThere) = (there.Contains(last), there.Contains(menu));
        if (lastThere && menuThere) return null;
        var car = menuThere ? menu : lastThere ? last
            : stock.FirstOrDefault(c => c.Equals(Fallback, StringComparison.OrdinalIgnoreCase)) ?? stock.First();
        return Set(car, path) ? (menuThere ? last : menu) : null;
    }

    static Spot? Find(byte[] d)
    {
        if (d.Length < 4 || !d.AsSpan(0, 4).SequenceEqual("GVAS"u8)) return null;
        var at = d.AsSpan().IndexOf(Marker);
        var size = at + Marker.Length;
        if (at < 0 || size + 4 > d.Length || (long)size + 4 + BitConverter.ToInt32(d, size) != d.Length) return null;
        var option = d.AsSpan(size).IndexOf(Option);
        if (option < 0) return null;
        option += size - 4; // its length comes first
        if (option - 4 < size + 4 || BitConverter.ToInt32(d, option) is var n && (n <= Option.Length || n > 128 || option + 4 + n > d.Length || d[option + 3 + n] != 0)) return null;
        if (BitConverter.ToInt32(d, option - 4) is < 1 or > 64) return null;
        if (Before(d, option - 4, size + 4) is not { } car || Before(d, car.At, size + 4) is not { } stage) return null;
        return new Spot(stage.Text, car.Text, car.At, size);
    }

    sealed record Use(string Car, long Ticks, int TicksAt);
    sealed record Used(int At, int End, List<Use> Cars) { public Use Newest => Cars.MaxBy(c => c.Ticks)!; }

    /// <summary>The cars' "last used" list, before the selected car; null when there isn't exactly one that fits.</summary>
    static Used? FindUsed(byte[] d)
    {
        if (Find(d) is not { } s) return null;
        Used? found = null;
        for (var p = s.SizeAt + 4; p + 4 < s.CarAt; p++)
        {
            if (List(d, p, s.CarAt) is not { } cars || List(d, cars.End, s.CarAt) == null) continue; // the locations' list follows
            if (found != null) return null;
            found = cars;
        }
        return found;
    }

    static readonly long Oldest = new DateTime(2020, 1, 1).Ticks, Latest = new DateTime(2100, 1, 1).Ticks;

    /// <summary>[i32 count] ([FString name][i64 ticks])… at <paramref name="at"/>, wholly before <paramref name="end"/>.</summary>
    static Used? List(byte[] d, int at, int end)
    {
        if (at + 4 > end || BitConverter.ToInt32(d, at) is var count && count is < 1 or > 5000) return null;
        var p = at + 4;
        var uses = new List<Use>();
        while (uses.Count < count)
        {
            if (p + 4 > end || BitConverter.ToInt32(d, p) is var n && (n is < 2 or > 128 || p + 4 + n + 8 > end || d[p + 3 + n] != 0)) return null;
            var name = Encoding.ASCII.GetString(d, p + 4, n - 1);
            var ticks = BitConverter.ToInt64(d, p + 4 + n);
            if (!IsRow(name) || ticks < Oldest || ticks > Latest) return null;
            uses.Add(new Use(name, ticks, p + 4 + n));
            p += 12 + n;
        }
        return new Used(at, p, uses);
    }

    /// <summary>The row name (an FString) that ends right before <paramref name="end"/>.</summary>
    static (string Text, int At)? Before(byte[] d, int end, int min)
    {
        if (end - 1 < min || d[end - 1] != 0) return null;
        var p = end - 1;
        while (p > min && IsRowChar((char)d[p - 1])) p--;
        var n = end - 1 - p;
        if (n == 0 || p - 4 < min || BitConverter.ToInt32(d, p - 4) != n + 1) return null;
        return (Encoding.ASCII.GetString(d, p, n), p - 4);
    }

    static bool IsRowChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '-';
    static bool IsRow(string s) => s.Length is > 0 and < 128 && s.All(IsRowChar);

    static byte[] Bytes(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var d = new byte[fs.Length];
        fs.ReadExactly(d);
        return d;
    }
}
