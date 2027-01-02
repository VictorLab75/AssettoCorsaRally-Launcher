namespace AcrLauncher.Core;

/// <summary>
/// The launcher's own small add-ons for the game (Settings, Extras): skip the title screens, a free Photo Mode
/// camera, livery pictures in the menus. They are one UE4SS mod shipped with the launcher (ue4ss\AcrLauncherExtras next
/// to the exe), installed when the first is switched on and kept out of the launcher's mods lists. What is on is written
/// to the mod's extras.txt, read by the game at its next start; its keys work like any other UE4SS mod's
/// (<see cref="ModKeys"/>). Car pictures: the livery pictures the player made or picked on the Cars page are copied to
/// the mod's car_pictures folder with an index (stock picture texture, car, livery, file); the mod shows the picture of
/// each car's picked livery in car select and on the race setup screen while the game runs.
/// </summary>
public static class Extras
{
    public const string ModName = "AcrLauncherExtras";
    public const string SkipTitles = "skip_titles", FreeCamera = "free_camera", CarPictures = "car_pictures";

    public static string BundledModDir => QuickLaunch.BundledDir(ModName);
    public static string ModDir(GameInstall g) => Path.Combine(g.Ue4ssModsDir, ModName);
    static string ConfigPath(GameInstall g) => Path.Combine(ModDir(g), "extras.txt");

    /// <summary>The player has the FreeCam mod on: it does the same as the free camera here, so this one stays off.</summary>
    public static bool OwnFreeCam(GameInstall g) =>
        Ue4ssMods.List(g).Any(m => m.Enabled && m.Name.Equals("FreeCam", StringComparison.OrdinalIgnoreCase));

    /// <summary>What the settings ask for and the game should run.</summary>
    public static List<string> Wanted(LauncherSettings s, GameInstall g)
    {
        var on = new List<string>();
        if (s.ExtraSkipTitles) on.Add(SkipTitles);
        if (s.ExtraFreeCamera && !OwnFreeCam(g)) on.Add(FreeCamera);
        if (s.ExtraCarPictures) on.Add(CarPictures);
        return on;
    }

    /// <summary>Puts the mod in the game as the settings ask: installed (or brought up to date) and switched on when
    /// something is on, switched off when nothing is. The player's keys (keys-user.txt) are never touched.</summary>
    /// <param name="pictures">the livery pictures to copy for <see cref="CarPictures"/>; null: not known yet (the cars
    /// are still being read), the copies already there stay as they are</param>
    public static void Apply(GameInstall g, LauncherSettings s, string? bundledDir = null, IReadOnlyList<CarPicture>? pictures = null)
    {
        var on = Wanted(s, g);
        // an extra switched on runs in UE4SS: put in when the game has none (a failure leaves the extras out, as before)
        if (on.Count > 0 && !Ue4ssRuntime.Present(g) && File.Exists(Path.Combine(Ue4ssRuntime.BundledDir, "ue4ss", "UE4SS.dll")))
            try { Ue4ssRuntime.Ensure(g); } catch (Exception) { }
        if (!Ue4ssMods.Installed(g)) return;
        var dir = ModDir(g);
        if (on.Count == 0 && !Directory.Exists(dir)) return;
        if (on.Count > 0)
        {
            var src = bundledDir ?? BundledModDir;
            if (Copy(Path.Combine(src, "Scripts", "main.lua"), Path.Combine(dir, "Scripts", "main.lua"))
                || !File.Exists(Path.Combine(dir, ModKeys.KeysFile)))
                Copy(Path.Combine(src, ModKeys.KeysFile), Path.Combine(dir, ModKeys.KeysFile));
        }
        var lines = new[] { "# written by the ACR Launcher (Settings, Extras), read by the mod when the game starts" }.Concat(on.Select(x => x + "=1")).ToArray();
        if (!File.Exists(ConfigPath(g)) || !File.ReadAllLines(ConfigPath(g)).SequenceEqual(lines)) File.WriteAllLines(ConfigPath(g), lines);
        if (on.Contains(CarPictures) && pictures != null) WritePictures(dir, pictures);
        else if (!on.Contains(CarPictures) && Directory.Exists(Path.Combine(dir, PicturesDir))) Directory.Delete(Path.Combine(dir, PicturesDir), true);
        var isOn = Ue4ssMods.IsOn(g, ModName);
        if (isOn != on.Count > 0) Ue4ssMods.SetEnabled(g, ModName, on.Count > 0);
    }

    /// <summary>A livery picture for the menus: the car's stock picture texture (DT_Cars.CarTexture's texture, its full
    /// path, e.g. /Game/Data/UITextures/Cars/T_Hyundai20.T_Hyundai20), the car's id and the livery's row as the game's save
    /// names them (or <see cref="DefaultLivery"/>, <see cref="AnyLivery"/>), the picture file, and the car's name (two cars of
    /// a mod can share one stock picture).</summary>
    public sealed record CarPicture(string Texture, string Car, string Livery, string File, string Name = "");

    /// <summary>In place of a livery's row: the picture of a car whose livery was never changed (the save has none for it),
    /// and the picture made for the car itself, shown for the liveries without one.</summary>
    public const string DefaultLivery = "*default", AnyLivery = "*car";

    /// <summary>The pictures of one car: its liveries', its default livery's, its own.</summary>
    /// <param name="liveries">every livery's row and its picture file, null without one</param>
    /// <param name="defaultLivery">the row of the livery the car starts with</param>
    /// <param name="carFile">the picture made for the car itself, null without one</param>
    public static IEnumerable<CarPicture> PicturesOf(string texturePath, string car, string name,
        IReadOnlyList<(string Row, string? File)> liveries, string? defaultLivery, string? carFile)
    {
        var texture = texturePath.LastIndexOf('.') > texturePath.LastIndexOf('/') ? texturePath
            : texturePath + "." + texturePath[(texturePath.LastIndexOf('/') + 1)..];
        foreach (var (row, file) in liveries)
        {
            if (file == null) continue;
            yield return new(texture, car, row, file, name);
            if (row == defaultLivery) yield return new(texture, car, DefaultLivery, file, name);
        }
        if (carFile != null) yield return new(texture, car, AnyLivery, carFile, name);
    }

    public const string PicturesDir = "car_pictures";

    /// <summary>Copies the pictures (only those that changed) and writes the index; files no longer listed go.</summary>
    public static void WritePictures(string modDir, IReadOnlyList<CarPicture> pictures)
    {
        var dir = Path.Combine(modDir, PicturesDir);
        Directory.CreateDirectory(dir);
        var lines = new List<string> { "# written by the ACR Launcher (Settings, Extras): stock picture texture, car, livery, file, car name" };
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var copied = new Dictionary<(string, string), string>(); // a picture listed twice for a car is copied once
        foreach (var p in pictures.Where(p => System.IO.File.Exists(p.File)))
        {
            var ext = Path.GetExtension(p.File).ToLowerInvariant();
            if (ext is not (".png" or ".jpg" or ".jpeg")) continue;
            if (!copied.TryGetValue((p.Car, p.File), out var rel))
            {
                copied[(p.Car, p.File)] = rel = Safe(p.Car) + "/" + Safe(p.Livery) + ext;
                var to = Path.Combine(dir, rel);
                Copy(p.File, to);
                keep.Add(Path.GetFullPath(to));
            }
            var line = string.Join('\t', p.Texture, p.Car, p.Livery, rel);
            lines.Add(p.Name == "" ? line : line + "\t" + p.Name.Replace('\t', ' ').ReplaceLineEndings(" "));
        }
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            if (!keep.Contains(Path.GetFullPath(f)) && !Path.GetFileName(f).Equals("index.txt", StringComparison.OrdinalIgnoreCase))
                try { System.IO.File.Delete(f); } catch { }
        foreach (var d in Directory.EnumerateDirectories(dir))
            if (!Directory.EnumerateFileSystemEntries(d).Any()) try { Directory.Delete(d); } catch { }
        var index = Path.Combine(dir, "index.txt");
        if (!System.IO.File.Exists(index) || !System.IO.File.ReadAllLines(index).SequenceEqual(lines)) System.IO.File.WriteAllLines(index, lines);
    }

    static string Safe(string name)
    {
        var bad = FileNames.Invalid;
        return new string(name.Select(c => bad.Contains(c) || c == '\t' ? '_' : c).ToArray()).Trim().TrimEnd('.');
    }

    static bool Copy(string from, string to)
    {
        var bytes = File.ReadAllBytes(from);
        if (File.Exists(to) && File.ReadAllBytes(to).AsSpan().SequenceEqual(bytes)) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.WriteAllBytes(to, bytes);
        return true;
    }

}
