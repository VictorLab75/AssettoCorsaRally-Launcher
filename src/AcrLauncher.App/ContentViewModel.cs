using System.Collections.ObjectModel;
using System.Windows.Input;
using AcrLauncher.Content;
using AcrLauncher.Core;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace AcrLauncher.App;

/// <summary>A car or stage card. The image is decoded (and cached) in the background when the list loads.</summary>
public sealed class ContentCard : Observable
{
    public required bool IsCar { get; init; }
    public required string Row { get; init; }
    // the texts follow the names the user gives (ContentViewModel.ApplyNames)
    public string Title { get; set { field = value; Raise(); } } = "";
    public string Subtitle { get; set { field = value; Raise(); } } = "";
    public required string Details { get; init; }
    public required ContentSource Source { get; init; }
    public ContentImage? Image { get; init; }
    public required ICommand Pick { get; init; }
    /// <summary>Opens the box that edits its names.</summary>
    public required ICommand EditNames { get; init; }
    /// <summary>Stages: the main stage (track) this variant belongs to.</summary>
    public string Group { get; set; } = "";
    /// <summary>Stages: the track row of the main stage.</summary>
    public string TrackRow { get; init; } = "";
    /// <summary>Stages: the surface rows ("Tarmac / Gravel"), which setups match on.</summary>
    public string Surface { get; init; } = "";
    /// <summary>Stages: the surface as the game names it in the launcher's language.</summary>
    public string SurfaceText => Stage?.SurfaceText is { Length: > 0 } t ? t : Surface;
    /// <summary>Stages: length and surface only (the main stage is shown above it).</summary>
    public string Meta { get; init; } = "";
    /// <summary>Everything the reader knows about the stage or car (locations, pictures, liveries…), with the user's names.</summary>
    public StageEntry? Stage { get; set; }
    public CarEntry? Car { get; set; }
    /// <summary>The same with the game's own names.</summary>
    public StageEntry? GameStage { get; init; }
    public CarEntry? GameCar { get; init; }
    /// <summary>The user's names and the game's: a car is found by either.</summary>
    public string SearchText => $"{Title} {Subtitle} {Details} {Source} " + (GameCar is { } c
        ? $"{NamedContent.BrandOf(c)} {c.Name} {NamedContent.ClassOf(c)}" : $"{GameStage?.TrackName} {GameStage?.StageName}");
    /// <summary>Saved in settings to find the same card again: "row@mod id" ("row@stock").</summary>
    public string Key => $"{Row}@{Source.ModId ?? "stock"}";

    /// <summary>The card's badge: Stock or Mod (which mod is in <see cref="SourceTip"/>, the badge's tooltip).</summary>
    public string SourceText => Source.IsStock ? L.T("Stock") : L.T("Mod");
    public string? SourceTip => Source.IsStock ? null :
        Source.Enabled ? L.F("From mod {0}", Source.ModId) : L.F("From mod {0} (disabled: not in the game right now)", Source.ModId);
    public bool IsMod => !Source.IsStock;
    public bool IsStage => !IsCar;
    public bool IsDisabled => !Source.Enabled;
    public double CardOpacity => Source.Enabled ? 1.0 : 0.55;
    public IBrush BadgeBrush => IsMod ? new SolidColorBrush(Color.Parse("#FF0018")) : new SolidColorBrush(Color.Parse("#99000000"));
    public IBrush BadgeText => IsMod ? new SolidColorBrush(Color.Parse("#FFFFFF")) : new SolidColorBrush(Color.Parse("#D6D8DC"));
    public Stretch ImageStretch => IsCar ? Stretch.Uniform : Stretch.UniformToFill;

    /// <summary>The user's picture shown instead of the game's (a car's picture or its livery's, a stage's), if any.</summary>
    public string? CustomPath { get; set; }
    /// <summary>Counts the times its picture was asked for: a slow decode must not replace a newer one.</summary>
    internal int PictureAsk { get; set; }
    public Bitmap? Bitmap { get; set { field = value; Raise(); Raise(nameof(NoImage)); } }
    public bool NoImage => Bitmap == null;
    public bool IsPicked { get; set { field = value; Raise(); } }
    /// <summary>Cars: the brand's logo.</summary>
    public BrandLogo Logo { get; set { field = value; Raise(); } } = BrandLogo.None;
    /// <summary>Cars: the livery and picture controls (made by Home), shared by the car picker and the Library.</summary>
    public CarTile? Tile { get; set { field = value; Raise(); Raise(nameof(HasTile)); } }
    public bool HasTile => Tile != null;
    /// <summary>Starred by the user.</summary>
    public bool IsFavorite { get; set { field = value; Raise(); Raise(nameof(FavoriteTip)); } }
    public string FavoriteTip => IsFavorite ? L.T("Remove from the favorites") : L.T("Add to the favorites");
    public ICommand? ToggleFavorite { get; init; }
}

/// <summary>A brand's logo: a picture of the game's, or else a bundled one-colour shape (<see cref="BrandLogos"/>).</summary>
public sealed record BrandLogo(Bitmap? Picture, Geometry? Shape)
{
    public static readonly BrandLogo None = new(null, null);
    public bool HasPicture => Picture != null;
    public bool HasShape => Picture == null && Shape != null;
}

/// <summary>Library: cars of one brand or class.</summary>
public sealed class CardGroup : Observable
{
    public required string Name { get; init; }
    public required IReadOnlyList<ContentCard> Cards { get; init; }
    public string CountText => L.N(Cards.Count, "{0} car", "{0} cars");
    /// <summary>Brands: the logo, once loaded.</summary>
    public BrandLogo Logo { get; set { field = value; Raise(); } } = BrandLogo.None;
}

/// <summary>A main stage (track) and its variants, folded in the Home picker.</summary>
public sealed class StageGroup : Observable
{
    public required string Name { get; init; }
    public required IReadOnlyList<ContentCard> Variants { get; init; }
    public ContentCard First => Variants[0];
    public string CountText => L.N(Variants.Count, "{0} variant", "{0} variants");
    public string SourceText => Variants.Select(v => v.SourceText).Distinct().Count() == 1 ? First.SourceText : L.T("Stock + mods");
    public bool IsOpen { get; set { field = value; Raise(); Raise(nameof(Glyph)); } }
    public string Glyph => IsOpen ? "▾" : "▸";
    public ICommand Toggle => new Command(() => IsOpen = !IsOpen);
    public bool HasPicked => Variants.Any(v => v.IsPicked);
}

public sealed class ContentViewModel : Observable
{
    readonly Func<GameInstall?> _game;
    readonly LauncherSettings _settings;
    ContentReader? _reader;
    /// <summary>The reader of the last load (null until cars and stages loaded).</summary>
    public ContentReader? Reader => _reader;
    List<ContentCard> _cars = [], _stages = [];
    CancellationTokenSource? _imagesCts;
    Task _imagesTask = Task.CompletedTask;

    /// <summary>The cards on screen in the library when cars are shown as one list (else: the groups below).</summary>
    public ObservableCollection<ContentCard> Items { get; } = [];
    public IReadOnlyList<ContentCard> AllCars => _cars;
    /// <summary>A surface row key (Tarmac, Gravel…) as the game names it in the launcher's language.</summary>
    public string SurfaceName(string key) => _surfaceNames.GetValueOrDefault(key) ?? key;
    IReadOnlyDictionary<string, string> _surfaceNames = new Dictionary<string, string>();
    public IReadOnlyList<ContentCard> AllStages => _stages;
    public ObservableCollection<ContentCard> RecentStages { get; } = [];

    // Home only offers what is in the game right now: cars and stages of turned-off mods are left out.
    public IReadOnlyList<ContentCard> DriveCars => _cars.Where(c => c.Source.Enabled).ToList();
    public IReadOnlyList<StageGroup> DriveStageGroups { get; private set; } = [];
    /// <summary>Library, stages view: the filtered stages under their main stage.</summary>
    public ObservableCollection<StageGroup> LibraryStageGroups { get; } = [];
    public ObservableCollection<CardGroup> LibraryCarGroups { get; } = [];

    static List<StageGroup> GroupStages(IEnumerable<ContentCard> stages) =>
        stages.GroupBy(s => s.Group).Select(g => new StageGroup { Name = g.Key, Variants = g.ToList() }).ToList();

    void RebuildDriveGroups()
    {
        DriveStageGroups = GroupStages(_stages.Where(s => s.Source.Enabled));
        foreach (var g in DriveStageGroups) g.IsOpen = g.HasPicked; // open on the stage that is picked
        Raise(nameof(DriveStageGroups)); Raise(nameof(DriveCars));
    }

    /// <summary>Raised on the UI thread when a load finished (cards may now be counted per mod).</summary>
    public event Action? Loaded;
    /// <summary>Raised on the UI thread after the user changed names (the same cards, with new texts).</summary>
    public event Action? NamesChanged;
    /// <summary>Raised on the UI thread with the game's events after cars and stages loaded.</summary>
    public event Action<ChallengeCatalog>? ChallengesLoaded;
    /// <summary>The game's rally weekend presets and time attack defaults (Rally page).</summary>
    public event Action<RallyCatalog>? RalliesLoaded;
    /// <summary>Raised on the UI thread with the game's setup labels after the events.</summary>
    public event Action<SetupLabels>? SetupLabelsLoaded;
    /// <summary>Raised on the UI thread with the game's race options (weather, race settings, driving aids).</summary>
    public event Action<List<GameOptionDef>>? OptionsLoaded;
    /// <summary>Raised on the UI thread with what the game builds its weather forecast from.</summary>
    public event Action<WeatherForecastData>? ForecastLoaded;

    /// <summary>A menu image as a PNG file (the content cache's copy); null when it can't be read now. Off the UI thread.</summary>
    public string? PngOf(ContentImage img)
    {
        try { return _reader?.GetPng(img, out _); } catch { return null; }
    }

    /// <summary>Any menu image (e.g. an event tile), decoded to a width; null when it can't be read now.</summary>
    public async Task<Bitmap?> LoadImageAsync(ContentImage img, int width)
    {
        if (_reader is not { } r) return null;
        return await Task.Run(() =>
        {
            try
            {
                var (slot, version) = r.CacheKey(img);
                return Thumb(slot, version, width, () => r.GetPng(img, out _));
            }
            catch { return null; }
        });
    }

    /// <summary>A brand logo at the width it is shown. The game's logos are 2:1 pictures the emblem fills (300 × 150);
    /// a mod's in another shape (JJ SimLab's Evo: a 512 × 512 square, the emblem squeezed in its upper part) is stretched
    /// to 2:1 as the game does, cut to what shows and centred on a 2:1 picture of its own, so it comes out at the same
    /// size and shape as the others.</summary>
    public async Task<Bitmap?> LoadLogoAsync(ContentImage img, int width)
    {
        if (_reader is not { } r) return null;
        return await Task.Run(() =>
        {
            try
            {
                var (slot, version) = r.CacheKey(img);
                string? png = null, made = null;
                try { return Thumb("logo_" + slot, version + "_2x1s", width, () => (png = r.GetPng(img, out _)) is { } p ? made = LogoTwoByOne(p) : null); }
                finally { if (made != null && made != png) try { File.Delete(made); } catch { } }
            }
            catch { return null; }
        });
    }

    /// <summary>The logo as a 2:1 picture (see <see cref="LoadLogoAsync"/>): the file itself when it is 2:1 already,
    /// else a new PNG in the temp folder.</summary>
    internal static string LogoTwoByOne(string png)
    {
        using var src = SkiaSharp.SKBitmap.Decode(png);
        if (src == null || src.Width == 2 * src.Height) return png;
        // the game stretches every logo to its 2:1 slot, and such a logo is drawn for it (the Evo's emblem is squeezed
        // in its square): stretched the same way first, so it keeps the shape the game shows
        using var bmp = new SkiaSharp.SKBitmap(2 * src.Height, src.Height, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Unpremul);
        using (var s = new SkiaSharp.SKCanvas(bmp))
        {
            s.Clear(SkiaSharp.SKColors.Transparent);
            using var paint = new SkiaSharp.SKPaint { FilterQuality = SkiaSharp.SKFilterQuality.High };
            s.DrawBitmap(src, new SkiaSharp.SKRect(0, 0, bmp.Width, bmp.Height), paint);
        }
        int x0 = bmp.Width, y0 = bmp.Height, x1 = -1, y1 = -1;
        for (int y = 0; y < bmp.Height; y++)
            for (int x = 0; x < bmp.Width; x++)
                if (bmp.GetPixel(x, y).Alpha > 16) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y); }
        if (x1 < 0) return png;
        int w = x1 - x0 + 1, h = y1 - y0 + 1;
        int ch = Math.Max(h, (w + 1) / 2), cw = 2 * ch;
        using var canvas = new SkiaSharp.SKBitmap(cw, ch, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Unpremul);
        using (var c = new SkiaSharp.SKCanvas(canvas))
        {
            c.Clear(SkiaSharp.SKColors.Transparent);
            c.DrawBitmap(bmp, new SkiaSharp.SKRect(x0, y0, x1 + 1, y1 + 1), new SkiaSharp.SKRect((cw - w) / 2f, (ch - h) / 2f, (cw + w) / 2f, (ch + h) / 2f));
        }
        var tmp = Path.Combine(Path.GetTempPath(), "acrl-logo-" + Guid.NewGuid().ToString("N") + ".png");
        using (var o = File.Create(tmp)) canvas.Encode(o, SkiaSharp.SKEncodedImageFormat.Png, 100);
        return tmp;
    }

    /// <summary>
    /// A picture at the width it is shown, from the cache of small copies (<see cref="ContentPaths.ThumbCache"/>):
    /// decoding the game's full-size pictures (stage backdrops are 7680 px wide) is what made them slow to show. Made
    /// from <paramref name="source"/> (a PNG or the user's picture) the first time, and again when the picture's
    /// version changes; the slot's earlier copy is deleted then. Call off the UI thread.
    /// </summary>
    static Bitmap? Thumb(string slot, string version, int width, Func<string?> source)
    {
        var dir = ContentPaths.ThumbCache(width);
        var file = Path.Combine(dir, slot + "_" + version + ".png");
        if (File.Exists(file))
            try { using var cached = File.OpenRead(file); return new Bitmap(cached); } catch { /* made again below */ }
        if (source() is not { } src) return null;
        Bitmap bmp;
        using (var fs = File.OpenRead(src)) bmp = Bitmap.DecodeToWidth(fs, width);
        try
        {
            Directory.CreateDirectory(dir);
            var tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            bmp.Save(tmp);
            File.Move(tmp, file, overwrite: true);
            ImageCacheFiles.DropOlder(dir, slot, file);
        }
        catch { /* shown anyway, cached next time */ }
        return bmp;
    }

    /// <summary><see cref="Thumb"/> for a picture file of the user's (its slot: the path; its version: size and time).</summary>
    static Bitmap? FileThumb(string path, int width)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists) return null;
        return Thumb(ImageCacheFiles.Hash("file|" + fi.FullName.ToLowerInvariant()), ImageCacheFiles.Hash($"{fi.Length}|{fi.LastWriteTimeUtc.Ticks}"), width, () => path);
    }

    /// <summary><see cref="Thumb"/> for a card's picture: the user's when set, else the game's.</summary>
    static Bitmap? CardThumb(ContentReader r, ContentCard card, int width)
    {
        if (card.CustomPath is { } custom) return FileThumb(custom, width);
        if (card.Image is not { } img) return null;
        var (slot, version) = r.CacheKey(img);
        return Thumb(slot, version, width, () => r.GetPng(img, out _));
    }

    public string Status { get; set { field = value; Raise(); } } = L.T("Not loaded yet.");
    public bool Loading { get; set { field = value; Raise(); Raise(nameof(NotLoading)); } }
    public bool NotLoading => !Loading;
    public bool NeedsSetup { get; set { field = value; Raise(); Raise(nameof(SetupPromptVisible)); } }

    // --- the prompt over the whole window while the game can't be read (first launch, or after an update) ---
    bool _setupPromptClosed; // "Later" or "Go to mappings": not again until the launcher starts again
    public bool SetupPromptVisible => NeedsSetup && !_setupPromptClosed && !MakingMappings && !NoticeVisible;
    public string SetupPromptText => OodleMissing
        ? L.T("To show cars and stages and handle mods, the launcher reads the game's files. It needs two things for that: " +
              "the Oodle runtime the files are compressed with, and the mappings of this game build. Download Oodle first, " +
              "then make the mappings in Settings: ACR starts briefly (about a minute) and closes again.")
        : L.T("To show cars and stages and handle mods, the launcher reads the game's files, and for that it needs the " +
              "mappings of this game build. Make them in Settings: ACR starts briefly (about a minute) and closes again.");
    public void CloseSetupPrompt() { _setupPromptClosed = true; Raise(nameof(SetupPromptVisible)); }
    public ICommand SetupPromptLaterCommand => new Command(CloseSetupPrompt);

    public string UsmapSetting { get; set { field = value; Raise(); } }
    public string OodleSetting { get; set { field = value; Raise(); } }

    public string Search { get; set { field = value; Raise(); _ = FilterSoonAsync(); } } = "";
    int _typed;
    /// <summary>Filters once the typing pauses, not at every letter.</summary>
    async Task FilterSoonAsync()
    {
        var n = ++_typed;
        await Task.Delay(150);
        if (n == _typed) ApplyFilter();
    }

    // Cars | Stages
    public bool ShowCars { get; private set; } = true;
    public bool CarsOn { get => ShowCars; set { if (value) SetKind(true); else Raise(); } }
    public bool StagesOn { get => !ShowCars; set { if (value) SetKind(false); else Raise(); } }
    public void SetKind(bool cars)
    {
        ShowCars = cars;
        Raise(nameof(CarsOn)); Raise(nameof(StagesOn)); Raise(nameof(KindTitle)); Raise(nameof(SearchHint));
        ApplyFilter();
    }
    public string KindTitle => ShowCars ? L.T("Cars") : L.T("Stages");
    public string SearchHint => ShowCars ? L.T("Search cars") : L.T("Search stages");
    public string CountText => L.F("{0} shown", _shown);
    int _shown;

    // cars: one list | by brand | by class (saved)
    string _carGroups = "";
    public bool GroupNone { get => _carGroups == ""; set => SetCarGroups("", value); }
    public bool GroupBrand { get => _carGroups == "Brand"; set => SetCarGroups("Brand", value); }
    public bool GroupClass { get => _carGroups == "Class"; set => SetCarGroups("Class", value); }
    void SetCarGroups(string g, bool on)
    {
        if (on && g != _carGroups)
        {
            _carGroups = g;
            _settings.LibraryCarGroups = g == "" ? null : g;
            try { _settings.Save(); } catch { }
        }
        Raise(nameof(GroupNone)); Raise(nameof(GroupBrand)); Raise(nameof(GroupClass));
        ApplyFilter();
    }
    /// <summary>Cars shown as one list (no grouping) / under brand or class headings.</summary>
    public bool CarsFlat => ShowCars && _carGroups == "";
    public bool CarsGrouped => ShowCars && _carGroups != "";

    // favorites: first, alone, or like any other (saved, for the cars and for the stages; the Library and Home's pickers)
    public FavoriteView CarFavorites { get; }
    public FavoriteView StageFavorites { get; }
    public FavoriteView LibraryFavorites => ShowCars ? CarFavorites : StageFavorites;
    /// <summary>Raised on the UI thread when a car (true) or a stage (false) was starred or unstarred, or they are shown another way.</summary>
    public event Action<bool>? FavoritesChanged;

    void ToggleFavorite(ContentCard card)
    {
        var on = !card.IsFavorite;
        var rows = card.IsCar ? _settings.FavoriteCars : _settings.FavoriteStages;
        rows.RemoveAll(r => r.Equals(card.Row, StringComparison.OrdinalIgnoreCase));
        if (on) rows.Add(card.Row);
        foreach (var c in (card.IsCar ? _cars : _stages).Where(c => c.Row.Equals(card.Row, StringComparison.OrdinalIgnoreCase))) c.IsFavorite = on;
        FavoritesUpdated(card.IsCar);
    }

    void FavoritesUpdated(bool cars)
    {
        try { _settings.Save(); } catch { }
        if (cars == ShowCars) ApplyFilter();
        else (cars ? CarFavorites : StageFavorites).Refresh();
        FavoritesChanged?.Invoke(cars);
    }

    /// <summary>Cars under headings, as the favorites are shown: a group of their own on top (first), or no other cars (only).</summary>
    public IEnumerable<(string Name, IReadOnlyList<ContentCard> Cars)> WithFavorites(IReadOnlyList<ContentCard> cars,
        Func<IReadOnlyList<ContentCard>, IEnumerable<(string Name, IReadOnlyList<ContentCard> Cars)>> groups)
    {
        if (CarFavorites.Only) return groups(cars.Where(c => c.IsFavorite).ToList());
        var first = CarFavorites.First ? cars.Where(c => c.IsFavorite).OrderBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase).ToList() : [];
        return first.Count == 0 ? groups(cars) : groups(cars.Where(c => !c.IsFavorite).ToList()).Prepend((L.T("Favorites"), first));
    }

    /// <summary>Modded cars or stages of disabled mods: not shown (they aren't in the game right now), only counted.</summary>
    public string DisabledText
    {
        get
        {
            var n = (ShowCars ? _cars : _stages).Count(c => c.IsMod && !c.Source.Enabled);
            return n == 0 ? "" : ShowCars
                ? L.N(n, "You have {0} modded car disabled", "You have {0} modded cars disabled")
                : L.N(n, "You have {0} modded stage disabled", "You have {0} modded stages disabled");
        }
    }
    public bool HasDisabled => DisabledText != "";

    // All | Stock | Mods
    string _source = "All";
    public bool SrcAll { get => _source == "All"; set => SetSource("All", value); }
    public bool SrcStock { get => _source == "Stock"; set => SetSource("Stock", value); }
    public bool SrcMods { get => _source == "Mods"; set => SetSource("Mods", value); }
    void SetSource(string s, bool on)
    {
        if (on) _source = s;
        Raise(nameof(SrcAll)); Raise(nameof(SrcStock)); Raise(nameof(SrcMods));
        ApplyFilter();
    }

    // Home picks
    public ContentCard? HomeCar { get; private set { field = value; Raise(); Raise(nameof(HasHomeStage)); } }
    public ContentCard? HomeStage { get; private set { field = value; Raise(); Raise(nameof(HasHomeStage)); Raise(nameof(NoHomeStage)); } }
    public bool HasHomeStage => HomeStage != null;
    public bool NoHomeStage => HomeStage == null;
    public Bitmap? HomeBackdrop { get; private set { field = value; Raise(); _ = BlurAsync(value); } }
    /// <summary>The backdrop, small and blurred, for under every page (an effect on the full picture was drawn again with every change on screen).</summary>
    public Bitmap? HomeBlur { get; private set { field = value; Raise(); } }

    async Task BlurAsync(Bitmap? of)
    {
        if (of == null) { HomeBlur = null; return; }
        Bitmap? blurred = null;
        try { blurred = await Task.Run(() => Blurred(of)); }
        catch (Exception ex) { App.LogError(ex); } // no backdrop then
        if (HomeBackdrop == of) HomeBlur = blurred; // not changed again meanwhile
    }

    /// <summary>A copy 256 px wide with three box blurs over it, which is close to a Gaussian one.</summary>
    internal static Bitmap Blurred(Bitmap of)
    {
        const int w = 256, radius = 2;
        var h = Math.Max(1, (int)Math.Round((double)w * of.PixelSize.Height / of.PixelSize.Width));
        using var small = of.CreateScaledBitmap(new Avalonia.PixelSize(w, h), BitmapInterpolationMode.HighQuality);
        var format = small.Format ?? Avalonia.Platform.PixelFormat.Bgra8888;
        if (format.BitsPerPixel != 32) throw new NotSupportedException($"pixel format {format}");
        byte[] a = new byte[w * h * 4], b = new byte[a.Length];
        var pin = System.Runtime.InteropServices.GCHandle.Alloc(a, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            small.CopyPixels(new Avalonia.PixelRect(0, 0, w, h), pin.AddrOfPinnedObject(), a.Length, w * 4);
            for (var pass = 0; pass < 3; pass++)
            {
                Box(a, b, 1, 0); // along the rows, then down the columns
                Box(b, a, 0, 1);
            }
            return new Bitmap(format, small.AlphaFormat ?? Avalonia.Platform.AlphaFormat.Premul, pin.AddrOfPinnedObject(),
                new Avalonia.PixelSize(w, h), new Avalonia.Vector(96, 96), w * 4);
        }
        finally { pin.Free(); }

        void Box(byte[] from, byte[] to, int dx, int dy)
        {
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    for (var c = 0; c < 4; c++)
                    {
                        var sum = 0;
                        for (var k = -radius; k <= radius; k++)
                            sum += from[(Math.Clamp(y + k * dy, 0, h - 1) * w + Math.Clamp(x + k * dx, 0, w - 1)) * 4 + c];
                        to[(y * w + x) * 4 + c] = (byte)(sum / (2 * radius + 1));
                    }
        }
    }
    public Bitmap? HomeCarImage { get; private set { field = value; Raise(); } }

    public ContentViewModel(Func<GameInstall?> game, LauncherSettings settings)
    {
        _game = game;
        _settings = settings;
        UsmapSetting = settings.Usmap ?? "";
        OodleSetting = settings.OodleDll ?? "";
        MappingsToolSetting = settings.MappingsTool ?? "";
        _carGroups = settings.LibraryCarGroups is "Brand" or "Class" ? settings.LibraryCarGroups : "";
        CarFavorites = new FavoriteView(L.T("All cars"), L.T("No favorites yet: click the star on a car to add it."), () => _cars,
            settings.FavoriteFilter, f => { settings.FavoriteFilter = f; FavoritesUpdated(true); });
        StageFavorites = new FavoriteView(L.T("All stages"), L.T("No favorites yet: click the star on a stage to add it."), () => _stages,
            settings.FavoriteStageFilter, f => { settings.FavoriteStageFilter = f; FavoritesUpdated(false); });
    }

    // --- make mappings with acr-mappings ---
    public string MappingsToolSetting { get; set { field = value; Raise(); Raise(nameof(ToolFoundText)); } } = "";
    public string ToolFoundText
    {
        get
        {
            var probe = new LauncherSettings { MappingsTool = MappingsToolSetting.Trim().Trim('"') is { Length: > 0 } t ? t : null };
            return MappingsMaker.FindTool(probe) is { } f ? L.F("Using {0}", f) : L.T("acr-mappings.exe not found: set its path above.");
        }
    }
    public bool AllowBuildMismatch { get; set { field = value; Raise(); } } = true; // safe: the made file is still checked on the stock tables
    public bool AutoMake
    {
        get => _settings.AutoMakeMappings;
        set { _settings.AutoMakeMappings = value; try { _settings.Save(); } catch { } Raise(); }
    }
    public bool ConfirmMake { get; set { field = value; Raise(); Raise(nameof(ShowMakeButton)); } }
    public bool MakingMappings { get; set { field = value; Raise(); Raise(nameof(ShowMakeButton)); Raise(nameof(SetupPromptVisible)); } }
    public bool ShowMakeButton => !ConfirmMake && !MakingMappings;
    public string MakeLog { get; set { field = value; Raise(); } } = "";
    CancellationTokenSource? _makeCts;

    public void AskMake() => ConfirmMake = true;
    public void CancelMake() { ConfirmMake = false; _makeCts?.Cancel(); }
    public ICommand AskMakeCommand => new Command(AskMake);
    public ICommand CancelMakeCommand => new Command(CancelMake);
    public ICommand MakeCommand => new Command(() => _ = MakeMappingsAsync());

    // --- automatic make after a game update ---
    /// <summary>The last load found no mappings for the build (Oodle was fine).</summary>
    public bool MappingsMissing { get; private set { field = value; Raise(); } }
    string? _loadedBuild;
    CancellationTokenSource? _autoCts;

    // One banner over every page: an offer, a countdown, progress, or the result.
    public bool NoticeVisible { get; private set { field = value; Raise(); Raise(nameof(SetupPromptVisible)); } }
    public string NoticeTitle { get; private set { field = value; Raise(); } } = "";
    public string NoticeText { get; private set { field = value; Raise(); } } = "";
    public bool NoticeOffer { get; private set { field = value; Raise(); } }   // Make now / Not now
    public bool NoticeBusy { get; private set { field = value; Raise(); } }    // progress bar
    public bool NoticeDone { get; private set { field = value; Raise(); } }    // Dismiss
    void Notice(string title, string text, bool offer = false, bool busy = false, bool done = false)
    {
        NoticeTitle = title; NoticeText = text; NoticeOffer = offer; NoticeBusy = busy; NoticeDone = done; NoticeVisible = true;
    }
    public ICommand MakeNowCommand => new Command(() =>
    {
        if (_autoCts != null) { _makeNow = true; _autoCts.Cancel(); } // ends the countdown and goes ahead
        else _ = AutoMakeAsync(countdown: false);
    });
    public ICommand NotNowCommand => new Command(() =>
    {
        _makeNow = false; _autoCts?.Cancel(); // in this order: cancelling goes straight on with the countdown's code
        MarkTried(); // not again for this build; Settings → Make mappings still works
        NoticeVisible = false;
    });
    public ICommand DismissCommand => new Command(() => NoticeVisible = false);
    bool _makeNow;

    void MarkTried()
    {
        if (_game()?.BuildId is { } b) { _settings.AutoMappingsTriedBuild = b; try { _settings.Save(); } catch { } }
    }

    bool ToolFound => MappingsMaker.FindTool(_settings) != null;

    /// <summary>
    /// Called when ACR has just closed. After an update the build changes, so the content is read again; if no
    /// mappings fit the new build, they are made after a short countdown the user can stop.
    /// </summary>
    public async Task OnGameClosedAsync()
    {
        var game = _game();
        if (game == null || MakingMappings || _autoCts != null) return;
        if (game.BuildId != _loadedBuild || NeedsSetup) await LoadAsync();
        if (MappingsMaker.ShouldAutoMake(_settings, game.BuildId, mappingsFit: !MappingsMissing, ToolFound))
            await AutoMakeAsync(countdown: true);
    }

    /// <summary>At start: if mappings are missing for this build, offer to make them (no countdown: ACR isn't
    /// something to start unasked when the launcher opens).</summary>
    void OfferAfterLoad()
    {
        var game = _game();
        if (!MappingsMissing || game == null || MakingMappings || _autoCts != null || GameProcess.IsRunning()) return;
        if (SetupPromptVisible) return; // the prompt over the window already asks
        if (!_settings.AutoMakeMappings || _settings.AutoMappingsTriedBuild == game.BuildId) return; // asked once per build
        if (!ToolFound) return; // Settings explains what is needed
        Notice(L.T("No mappings for this game build"), L.F("ACR build {0} has no mappings yet, so cars and stages can't be read. " +
               "Make them now? ACR starts briefly (about a minute) and closes again.", game.BuildId), offer: true);
    }

    async Task AutoMakeAsync(bool countdown)
    {
        var build = _game()?.BuildId;
        if (countdown)
        {
            _autoCts = new CancellationTokenSource();
            _makeNow = true;
            try
            {
                for (var s = 20; s > 0; s--)
                {
                    Notice(L.T("ACR was updated"), L.F("No mappings fit build {0} yet. Making them in {1} s: ACR starts briefly " +
                           "(about a minute) and closes again. Don't start a game meanwhile.", build, s), offer: true);
                    await Task.Delay(1000, _autoCts.Token);
                }
            }
            catch (OperationCanceledException) { }
            finally { _autoCts = null; }
            if (!_makeNow) return; // "Not now"
        }
        MarkTried(); // once per build, whatever the outcome
        // After an update the tool's signatures are usually for the previous build: try anyway, the result is checked.
        await MakeMappingsAsync(allowMismatch: true);
    }

    /// <summary>Windows refused to let the tool read the game: it can be tried as administrator.</summary>
    public bool CanTryAsAdmin { get; private set { field = value; Raise(); } }
    public ICommand TryAsAdminCommand => new Command(() => _ = MakeMappingsAsync(_lastMismatch, asAdmin: true));
    bool? _lastMismatch;

    public async Task MakeMappingsAsync(bool? allowMismatch = null, bool asAdmin = false)
    {
        ConfirmMake = false;
        var game = _game();
        if (game == null || MakingMappings) return;
        _settings.MappingsTool = MappingsToolSetting.Trim().Trim('"') is { Length: > 0 } t ? t : null;
        var tool = MappingsMaker.FindTool(_settings);
        if (tool == null) { MakeLog = L.T("acr-mappings.exe not found: set its path above."); return; }
        MarkTried(); // saves the settings too; no automatic retry for this build after this
        try { _settings.Save(); } catch { /* the path is still used for this run */ }

        CanTryAsAdmin = false;
        _lastMismatch = allowMismatch;
        MakingMappings = true;
        _makeCts = new CancellationTokenSource();
        MappingsMaker.Result? r = null;
        Notice(L.T("Making mappings"), L.T("Starting…"), busy: true);
        try
        {
            await ReleaseFilesAsync(); // reopened by the reload below
            r = await MappingsMaker.MakeAsync(game, _settings, tool,
                m => Dispatcher.UIThread.Post(() => { MakeLog = m; if (NoticeBusy) NoticeText = m; }), force: true,
                allowBuildMismatch: allowMismatch ?? AllowBuildMismatch, ct: _makeCts.Token, asAdmin: asAdmin);
            MakeLog = r.Message;
            UsmapSetting = _settings.Usmap ?? ""; OodleSetting = _settings.OodleDll ?? "";
        }
        // the notice must not keep its progress bar, and the content must come back, whatever went wrong
        catch (OperationCanceledException) { MakeLog = L.T("Stopped."); }
        catch (Exception ex) { MakeLog = L.F("Error: {0}", ex.Message); r = null; }
        finally { MakingMappings = false; }
        CanTryAsAdmin = r?.Denied == true;
        Notice(r?.Ok == true ? L.T("Mappings ready") : L.T("Mappings not made"), r?.Message ?? MakeLog, done: true);
        await LoadAsync();
    }

    /// <summary>"Find again": forget the saved paths and search this PC again.</summary>
    public void FindAgain()
    {
        _settings.Usmap = null;
        _settings.OodleDll = null;
        _ = LoadAsync();
    }

    // --- Oodle download: only on the player's click ---
    /// <summary>The last load found no Oodle runtime on this PC (not even in another game's folder).</summary>
    public bool OodleMissing { get; private set { field = value; Raise(); Raise(nameof(ShowOodleDownload)); Raise(nameof(SetupPromptText)); } }
    public bool DownloadingOodle { get; private set { field = value; Raise(); Raise(nameof(ShowOodleDownload)); } }
    public bool ShowOodleDownload => OodleMissing && !DownloadingOodle;
    public string OodleLog { get; private set { field = value; Raise(); } } = "";
    public ICommand DownloadOodleCommand => new Command(() => _ = DownloadOodleAsync());

    public async Task DownloadOodleAsync()
    {
        if (DownloadingOodle) return;
        DownloadingOodle = true;
        OodleLog = Status = L.T("Downloading Oodle from the OodleUE project on GitHub…");
        try
        {
            var (ok, message) = await ToolsLocator.DownloadOodleAsync(_settings, _game());
            OodleLog = Status = message;
            if (!ok) return;
            OodleSetting = _settings.OodleDll ?? "";
            OodleMissing = false;
        }
        finally { DownloadingOodle = false; }
        await LoadAsync();
    }

    public void SaveSetup()
    {
        _settings.Usmap = string.IsNullOrWhiteSpace(UsmapSetting) ? null : UsmapSetting.Trim().Trim('"');
        _settings.OodleDll = string.IsNullOrWhiteSpace(OodleSetting) ? null : OodleSetting.Trim().Trim('"');
        try { _settings.Save(); } catch (Exception ex) { Status = L.F("Could not save settings: {0}", ex.Message); return; }
        _ = LoadAsync();
    }

    static bool _cacheTidied;

    bool _loadAgain;

    /// <summary>Reads stock + every mod (enabled or not). Safe to call again after mods change: asked for during a load, it
    /// runs once more after it.</summary>
    public async Task LoadAsync()
    {
        if (Loading) { _loadAgain = true; return; }
        do { _loadAgain = false; await LoadOnceAsync(); } while (_loadAgain);
    }

    async Task LoadOnceAsync()
    {
        ContentReader? read = null;
        var game = _game();
        if (game == null) { Status = L.T("Game not found: choose its folder in Settings."); return; }
        Loading = true;
        if (!_cacheTidied) { _cacheTidied = true; _ = Task.Run(() => ImageCacheFiles.Tidy(ContentPaths.ImageCache)); }
        var done = _loadDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await ReleaseCoreAsync();
            void Report(string m) => Dispatcher.UIThread.Post(() => Status = m);

            // Use the saved mappings + Oodle if they still read this build; otherwise find them on this PC.
            var usmap = ContentReader.ResolveUsmap(_settings.Usmap, game.BuildId);
            var oodle = _settings.OodleDll;
            ContentReader? reader = null;
            if (usmap != null && oodle != null && File.Exists(oodle))
            {
                var r = new ContentReader(game, usmap, oodle, ContentPaths.ImageCache);
                if ((await Task.Run(r.CheckStock)).ok) reader = r;
                else { r.Dispose(); Report(L.T("Saved mappings do not read this build (game updated?); searching…")); }
            }
            if (reader == null)
            {
                var found = await Task.Run(() => ToolsLocator.Discover(game, _settings, Report, ignoreSettings: usmap != null));
                UsmapSetting = _settings.Usmap ?? ""; OodleSetting = _settings.OodleDll ?? "";
                if (!found.Ok)
                {
                    NeedsSetup = true;
                    MappingsMissing = found.Oodle != null; // Oodle is there: only the build's mappings are missing
                    OodleMissing = found.Oodle == null;
                    _loadedBuild = game.BuildId;
                    Status = found.Log.LastOrDefault() ?? L.T("Mappings / Oodle not found.");
                    Dispatcher.UIThread.Post(OfferAfterLoad);
                    return;
                }
                reader = new ContentReader(game, found.Usmap!, found.Oodle!, ContentPaths.ImageCache);
            }
            NeedsSetup = false;
            MappingsMissing = false;
            OodleMissing = false;
            _loadedBuild = game.BuildId;
            _reader = reader;
            StartupLog.Mark("mappings checked");
            var mods = ModScanner.ScanAll(game);
            var cat = await Task.Run(() => reader.Read(mods, Report));
            StartupLog.Mark("cars and stages read");
            _surfaceNames = new Dictionary<string, string>(cat.SurfaceNames, StringComparer.OrdinalIgnoreCase);

            _countryFlags = cat.CountryFlags;

            Checks = cat.Checks;
            Editor = null;
            _cars = cat.Cars.Select(c => Card(true, c.Row, "", c.Source,
                c.Images.FirstOrDefault(i => i.Kind == "Car") ?? c.Images.FirstOrDefault(), car: c)).ToList();
            _stages = cat.Stages.Select(s => Card(false, s.Row,
                $"{(s.LengthKm is { } k2 ? $"{k2:0.0} km" : "")}{(s.SurfaceText != "" ? " · " + s.SurfaceText : "")}".TrimStart(' ', '·'),
                s.Source,
                s.Images.FirstOrDefault(i => i.Kind == "Variant") ?? s.Images.FirstOrDefault(i => i.Kind == "Lobby"),
                s.TrackRow, s.Surface, stage: s)).ToList();
            ApplyNames();
            Raise(nameof(AllCars)); Raise(nameof(AllStages));
            RestoreHome();
            RebuildDriveGroups();
            ApplyFilter();

            var notes = cat.RowConflicts.Select(kv => L.F("{0} added by {1}", kv.Key, string.Join(L.T(" and "), kv.Value)))
                .Concat(cat.Problems).ToList();
            Status = L.F("{0} cars ({1} from mods), {2} stages ({3} from mods).", _cars.Count, _cars.Count(c => c.IsMod), _stages.Count, _stages.Count(c => c.IsMod)) +
                     (notes.Count > 0 ? "  ! " + string.Join("; ", notes) : "");
            Loaded?.Invoke();
            StartupLog.Mark("cars and stages shown");

            // Home's weather and options before any picture: a quick launch can be pressed from here on, and the first time the
            // pictures keep the reader busy for seconds. First the forecast (it says where snow is allowed), then the race
            // options (DA_*Option assets).
            WeatherForecastData? forecast = null;
            try { forecast = await Task.Run(() => reader.ReadWeatherForecast()); }
            catch (Exception ex) { Status += "  ! " + L.F("weather forecast: {0}", ex.Message); }
            if (forecast != null) ForecastLoaded?.Invoke(forecast);
            try { OptionsLoaded?.Invoke(await Task.Run(() => reader.ReadGameOptions())); }
            catch (Exception ex) { Status += "  ! " + L.F("race options: {0}", ex.Message); }
            StartupLog.Mark("weather and options read");

            // The pictures, Home's first (from the small copies once cached: no wait for the reads below, which share
            // the reader's lock with a picture decoded the first time).
            var order = new[] { HomeStage, HomeCar }.OfType<ContentCard>()
                .Concat(_cars).Concat(_stages).Distinct().ToList();
            _imagesCts = new CancellationTokenSource();
            _imagesTask = LoadImagesAsync(reader, order, _imagesCts.Token);

            // The game's events (challenges + medal targets) come from the same stock containers.
            try { ChallengesLoaded?.Invoke(await Task.Run(reader.ReadChallenges)); }
            catch (Exception ex) { Status += "  ! " + L.F("events: {0}", ex.Message); }
            try { RalliesLoaded?.Invoke(await Task.Run(reader.ReadRallies)); }
            catch (Exception ex) { Status += "  ! " + L.F("rallies: {0}", ex.Message); }
            // Setup names, units and help text (DA_CarSetupDefinition).
            try { SetupLabelsLoaded?.Invoke(await Task.Run(() => reader.ReadSetupLabels(mods))); }
            catch (Exception ex) { Status += "  ! " + L.F("setup labels: {0}", ex.Message); }
            read = reader;
        }
        catch (Exception ex) { App.LogError(ex); Status = L.F("Could not read content: {0}", ex.Message); } // logged: nothing is listed then
        finally
        {
            Loading = false; done.TrySetResult();
            StartupLog.Mark("content read");
            StartupLog.Save();
        }
        if (read != null) _ = GiveBackAsync(read, _imagesTask);
    }

    /// <summary>Once a load is done to its last picture: the mods' containers are closed (one needed again opens again) and
    /// the memory the reading took goes back to Windows.</summary>
    async Task GiveBackAsync(ContentReader reader, Task pictures)
    {
        try { await pictures; } catch { /* cancelled */ }
        if (_reader != reader) return;
        await Task.Run(() =>
        {
            if (_reader != reader) return;
            reader.CloseMods();
            reader.LetGoOfStock();
            MemoryCap.GiveBack();
        });
    }

    /// <summary>Nobody looks at the launcher for a while (the game started, another window is used): the pages not on screen, and what
    /// was read for them, go back to Windows.</summary>
    public event Action? Unseen;
    /// <inheritdoc cref="Unseen"/>
    public void GiveBackUnseen()
    {
        Unseen?.Invoke();
        if (Loading) return; // it does so itself when it ends
        _ = Task.Run(() => { _reader?.LetGoOfStock(); MemoryCap.GiveBack(); });
    }

    ContentCard Card(bool isCar, string row, string meta, ContentSource src,
        ContentImage? img, string trackRow = "", string surface = "", StageEntry? stage = null, CarEntry? car = null)
    {
        ContentCard? card = null;
        card = new ContentCard
        {
            IsCar = isCar, Row = row, Meta = meta, Details = row, Source = src, Image = img,
            TrackRow = trackRow, Surface = surface, Stage = stage, Car = car, GameStage = stage, GameCar = car,
            Pick = new Command(() => Pick(card!)), EditNames = new Command(() => Editor = MakeEditor(card!)),
            ToggleFavorite = new Command(() => ToggleFavorite(card!)),
            IsFavorite = (isCar ? _settings.FavoriteCars : _settings.FavoriteStages).Contains(row, StringComparer.OrdinalIgnoreCase),
        };
        return card;
    }

    // --- names of the user's own (NameEdits) ---
    IReadOnlyDictionary<string, ContentImage> _countryFlags = new Dictionary<string, ContentImage>();

    /// <summary>Writes the texts of every card: the game's names, or the user's where set.</summary>
    void ApplyNames()
    {
        var named = NamedContent.Cars(_cars.Select(x => x.GameCar!), _settings.Names);
        var brands = named.Select(c => c.ManufacturerName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var (card, c) in _cars.Zip(named))
        {
            card.Car = c;
            card.Title = NamedContent.FullName(c.Name, c.ManufacturerName, brands); // the brand is in it: not again below
            card.Subtitle = string.Join(" · ", new[] { c.ClassName, c.Year?.ToString() ?? "" }.Where(s => s != ""));
        }
        foreach (var card in _stages)
        {
            var s = card.Stage = NamedContent.Stage(card.GameStage!, _settings.Names, _countryFlags);
            card.Title = s.StageName;
            card.Group = s.TrackName;
            card.Subtitle = $"{s.TrackName}{(s.LengthKm is { } k ? $" · {k:0.0} km" : "")}{(s.SurfaceText != "" ? " · " + s.SurfaceText : "")}";
        }
        _brandLogos.Clear();
        _ = LoadCardLogosAsync(_cars);
    }

    /// <summary>The names being edited (the box over the window), or null.</summary>
    public NameEditor? Editor { get; private set { field = value; Raise(); Raise(nameof(HasEditor)); } }
    public bool HasEditor => Editor != null;

    NameEditor MakeEditor(ContentCard card)
    {
        static List<string> Used(IEnumerable<string> names) =>
            names.Where(n => n != "").Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        NameField Own(string label, string key, string game, string shown, string note = "", IReadOnlyList<string>? used = null) => new()
        {
            Label = label, Game = game, Text = shown, Note = note, Suggestions = used ?? [],
            Keep = (f, names) => NameEdits.Set(names, key, f.Text, game),
        };
        // a brand or class: for all its cars, or this one only
        NameField Shared(string label, string row, string game, string shown, string sharedKey, string ownKey, IReadOnlyList<string> used) => new()
        {
            Label = label, Game = game, Text = shown, Suggestions = used,
            AllText = row == "" ? "" : L.F("Change it for every {0} car", game), All = row != "" && !_settings.Names.ContainsKey(ownKey),
            Keep = (f, names) => NameEdits.SetShared(names, sharedKey, ownKey, f.Text, game, f.All),
        };
        List<NameField> fields;
        if (card is { GameCar: { } g, Car: { } c })
            fields =
            [
                Own(L.T("Name"), NameEdits.Car(g.Row), g.Name, c.Name),
                Shared(L.T("Brand"), g.Manufacturer, NamedContent.BrandOf(g), c.ManufacturerName,
                    NameEdits.Brand(g.Manufacturer), NameEdits.CarBrand(g.Row), Used(_cars.Select(x => x.Car!.ManufacturerName))),
                Shared(L.T("Class"), g.Class, NamedContent.ClassOf(g), c.ClassName,
                    NameEdits.Class(g.Class), NameEdits.CarClass(g.Row), Used(_cars.Select(x => x.Car!.ClassName))),
                // its liveries that aren't the game's: the player's own, and mods'
                .. GameLiveriesOf(card).Where(l => !l.IsStock).Select((l, i) => Own(i == 0 ? L.T("Liveries") : "", NameEdits.Livery(g.Row, l.Row), l.Name,
                    NameEdits.Get(_settings.Names, NameEdits.Livery(g.Row, l.Row), l.Name))),
            ];
        else
        {
            var gs = card.GameStage!;
            var s = card.Stage!;
            var rally = NamedContent.RallyKey(gs);
            fields =
            [
                Own(L.T("Name"), NameEdits.Stage(gs.Row), gs.StageName, s.StageName),
                Own(L.T("Main stage"), NameEdits.Track(gs.TrackRow), gs.TrackName, s.TrackName, L.T("For all its variants")),
                Own(L.T("Rally"), NameEdits.Rally(rally), gs.LocationName, s.LocationName, L.T("For every stage of this rally")),
                Own(L.T("Country"), NameEdits.Country(rally), gs.CountryName, s.CountryName, L.T("For every stage of this rally"),
                    Used(_countryFlags.Keys.Concat(_stages.Select(x => x.Stage!.CountryName)))),
            ];
        }
        return new NameEditor(card.Title, fields, SaveNames, () => Editor = null, card.IsCar ? MakePicture(card) : MakeStagePicture(card));
    }

    // --- car pictures ---
    /// <summary>Renders car pictures with Car Studio, or null (tests).</summary>
    public PictureRender? Studio { get; set; }
    /// <summary>The icon and picture of a livery being changed (the box over the window), or null.</summary>
    public LiveryPictures? LiveryBox { get; private set { field = value; Raise(); Raise(nameof(HasLiveryBox)); } }
    public bool HasLiveryBox => LiveryBox != null;

    /// <summary>Opens the box with a livery's icon and picture.</summary>
    /// <param name="icon">the icon shown for it now</param>
    public void OpenLiveryPictures(ContentCard card, LiveryEntry livery, Func<Task<Bitmap?>> icon)
    {
        string iconKey = CustomImages.LiveryIconKey(card.Key, livery.Row), pictureKey = CustomImages.LiveryKey(card.Key, livery.Row);
        LiveryPictures? box = null;
        async Task Show()
        {
            box!.HasOwnIcon = _settings.CarImages.ContainsKey(iconKey);
            box.HasOwnPicture = _settings.CarImages.ContainsKey(pictureKey);
            box.Icon = await icon();
            box.Picture = _settings.CarImages.TryGetValue(pictureKey, out var p) ? await LoadFileAsync(p, 480) : null;
        }
        async Task Set(string key, string? file)
        {
            box!.Error = "";
            var err = await SetCustomImageAsync(key, file, card);
            if (err != null && LiveryBox == box) box.Error = err;
            else if (err != null) ShowProblem(L.T("Livery picture"), err);
            await Show();
        }
        if (Studio is { Running: false } st) st.Error = "";
        box = new LiveryPictures
        {
            Card = card, Livery = livery.Name, Studio = Studio, Closed = () => LiveryBox = null,
            SetIcon = f => Set(iconKey, f), SetPicture = f => Set(pictureKey, f),
            StartRender = async () =>
            {
                if (Studio is not { } studio || !studio.CanStart()) return;
                var made = await studio.RunAsync(card, livery);
                if (made != null) await Set(pictureKey, made);
                else if (studio.HasError && LiveryBox != box) ShowProblem(L.T("Livery picture"), studio.Error);
            },
        };
        LiveryBox = box;
        _ = Show();
    }

    /// <summary>Raised on the UI thread after a stage's or car's picture, or one of its liveries', was set or removed.</summary>
    public event Action<ContentCard>? PictureChanged;

    List<UserLivery> _playerLiveries = [];

    /// <summary>Reads the player's own liveries again; true when they are not the ones shown.</summary>
    public bool ReadPlayerLiveries()
    {
        List<UserLivery> now;
        try { now = AcrLauncher.Core.Liveries.List().Where(l => l.Enabled).OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); }
        catch { now = []; }
        if (now.SequenceEqual(_playerLiveries)) return false;
        _playerLiveries = now;
        return true;
    }

    /// <summary>A car's liveries: the game's or its mod's, then the player's own for it (their folder has the car's name,
    /// in the game's own spelling: case doesn't count). With the names the user gave them.</summary>
    public List<LiveryEntry> LiveriesOf(ContentCard card) => GameLiveriesOf(card)
        .Select(l => l.IsStock ? l : l with { Name = NameEdits.Get(_settings.Names, NameEdits.Livery(card.Row, l.Row), l.Name) }).ToList();

    /// <summary>The same with their own names (a player's livery: its folder's).</summary>
    List<LiveryEntry> GameLiveriesOf(ContentCard card)
    {
        var list = (card.Car?.Liveries ?? []).ToList();
        foreach (var l in _playerLiveries.Where(l => l.Car.Equals(card.Row, StringComparison.OrdinalIgnoreCase)))
            list.Add(new LiveryEntry(AcrLauncher.Core.Liveries.GameRow(l), l.Name, null, IsStock: false) { Folder = l.Folder, IconFile = l.HasIcon ? l.Icon : null });
        return list;
    }

    /// <summary>The livery picked for a car, if it still has it.</summary>
    public LiveryEntry? PickedLivery(ContentCard card) =>
        _settings.CarLiveries.TryGetValue(card.Row, out var row) ? LiveriesOf(card).FirstOrDefault(l => l.Row == row) : null;

    /// <summary>The livery the car's own picture shows: the game names its row like the car's (a mod that doesn't: its first).</summary>
    public static bool IsDefaultLivery(ContentCard card, string row)
    {
        var all = card.Car?.Liveries ?? [];
        return (all.FirstOrDefault(l => l.Row.Equals(card.Row, StringComparison.OrdinalIgnoreCase)) ?? all.FirstOrDefault())?.Row == row;
    }

    static string StageImageKey(ContentCard card) => CustomImages.StageKey(card.TrackRow != "" ? card.TrackRow : card.Row, card.Source.ModId);

    PictureField MakeStagePicture(ContentCard card)
    {
        var key = StageImageKey(card);
        PictureField? p = null;
        p = new PictureField
        {
            Card = card, HasOwn = _settings.CarImages.ContainsKey(key),
            For = L.T("Picture for the stage and all its variants"), PickTitle = L.F("Picture for {0}", card.Group != "" ? card.Group : card.Title),
            Tip = L.T("Shown in the launcher only (PNG, JPG, WebP or BMP; a copy is kept)."),
            Set = async file =>
            {
                p!.Error = "";
                p.Error = await SetCustomImageAsync(key, file, card) ?? "";
                p.HasOwn = _settings.CarImages.ContainsKey(key);
            },
        };
        return p;
    }

    PictureField MakePicture(ContentCard card)
    {
        // the picked livery's picture, or the car's when it wears its standard one (unless that one has a picture already)
        var picked = PickedLivery(card);
        if (picked != null && IsDefaultLivery(card, picked.Row) && !_settings.CarImages.ContainsKey(CustomImages.LiveryKey(card.Key, picked.Row))) picked = null;
        var key = picked != null ? CustomImages.LiveryKey(card.Key, picked.Row) : CustomImages.CarKey(card.Key);
        PictureField? p = null;
        async Task Set(string? file)
        {
            var err = await SetCustomImageAsync(key, file, card);
            if (err != null && Studio is { } s && Editor?.Picture == p) s.Error = err;
            else if (err != null) ShowProblem(L.T("Car picture"), err);
            p!.HasOwn = _settings.CarImages.ContainsKey(key);
        }
        if (Studio is { Running: false } st) st.Error = "";
        p = new PictureField
        {
            Card = card, Set = Set, Studio = Studio, HasOwn = _settings.CarImages.ContainsKey(key),
            For = picked != null ? L.F("Picture for the livery {0}", picked.Name) : L.T("Picture for the car"),
            PickTitle = L.F("Picture for {0}", picked?.Name ?? card.Title),
            Tip = L.T("Shown in the launcher only (PNG, JPG, WebP or BMP; a copy is kept). A picked livery's own picture comes first."),
            StartRender = async () =>
            {
                if (Studio is not { } studio || !studio.CanStart()) return;
                var made = await studio.RunAsync(card, picked);
                if (made != null) await Set(made);
                else if (studio.HasError && Editor?.Picture != p) ShowProblem(L.T("Car picture"), studio.Error);
            },
        };
        return p;
    }

    void SaveNames(NameEditor editor)
    {
        var before = new Dictionary<string, string>(_settings.Names, StringComparer.OrdinalIgnoreCase);
        foreach (var f in editor.Fields) f.Keep(f, _settings.Names);
        Editor = null;
        try { _settings.Save(); }
        catch (Exception ex)
        {
            _settings.Names = before;
            ShowProblem(L.T("Edit the names"), L.F("Could not save settings: {0}", ex.Message));
            return;
        }
        ApplyNames();
        RebuildDriveGroups();
        ApplyFilter();
        NamesChanged?.Invoke();
    }

    async Task LoadImagesAsync(ContentReader reader, List<ContentCard> cards, CancellationToken ct)
    {
        foreach (var card in cards)
        {
            if (ct.IsCancellationRequested) return;
            var ask = ++card.PictureAsk;
            card.CustomPath = CustomImageFor(card);
            if (card.Image == null && card.CustomPath == null) continue;
            var bmp = await Task.Run(() => CardThumb(reader, card, 360), ct)
                .ContinueWith(t => t.IsCompletedSuccessfully ? t.Result : null);
            if (ct.IsCancellationRequested) return;
            if (ask != card.PictureAsk) continue; // changed meanwhile: that one shows itself
            card.Bitmap = bmp;
            if (card == HomeStage || card == HomeCar) await LoadHomeImageAsync(card);
        }
    }

    /// <summary>Home shows the stage's loading picture (tile and blurred backdrop) and the car larger than the cards.</summary>
    async Task LoadHomeImageAsync(ContentCard card)
    {
        // a slow decode must not replace a newer choice
        var ask = card.IsCar ? ++_homeCarAsk : ++_homeStageAsk;
        bool Current() => card.IsCar ? card == HomeCar && ask == _homeCarAsk : card == HomeStage && ask == _homeStageAsk;
        card.CustomPath = CustomImageFor(card);
        if (!card.IsCar && card.CustomPath == null && card.Stage?.Images.FirstOrDefault(i => i.Kind == "Loading") is { } loading)
        {
            var big = await LoadImageAsync(loading, 1920);
            if (big != null)
            {
                if (Current()) HomeBackdrop = big;
                return;
            }
        }
        if (_reader is not { } r) return;
        var bmp = await Task.Run(() => { try { return CardThumb(r, card, card.IsCar ? 1000 : 1920); } catch { return null; } });
        if (!Current()) return;
        if (card.IsCar) HomeCarImage = bmp; else HomeBackdrop = bmp;
    }
    int _homeCarAsk, _homeStageAsk;

    /// <summary>The user's picture for a stage's card: its main stage's. For a car's: its picked livery's picture when there is one, else the car's own,
    /// else the Car Studio's first 3/4 render of the car; null when nothing is set or the copy
    /// is gone.</summary>
    public string? CustomImageFor(ContentCard card)
    {
        if (!card.IsCar) return _settings.CarImages.TryGetValue(StageImageKey(card), out var sp) && File.Exists(sp) ? sp : null;
        if (_settings.CarLiveries.TryGetValue(card.Row, out var livery)
            && _settings.CarImages.TryGetValue(CustomImages.LiveryKey(card.Key, livery), out var lp) && File.Exists(lp))
            return lp;
        if (_settings.CarImages.TryGetValue(CustomImages.CarKey(card.Key), out var cp) && File.Exists(cp)) return cp;
        return null;
    }

    /// <summary>Stores (or with null, removes) the user's picture for a key and shows it again where it is used.
    /// Returns an error, or null when it worked.</summary>
    public async Task<string?> SetCustomImageAsync(string key, string? source, ContentCard card)
    {
        try
        {
            if (source != null)
            {
                // Must decode here, or the card would silently keep the game's picture.
                await Task.Run(() =>
                {
                    using var fs = File.OpenRead(source);
                    try { using var _ = Bitmap.DecodeToWidth(fs, 64); }
                    catch { throw new InvalidDataException(L.T("the file isn't a picture the launcher can read.")); } // Avalonia's own error says nothing
                });
                _settings.CarImages[key] = CustomImages.Store(CustomImages.DefaultDir, source, key);
            }
            else if (_settings.CarImages.Remove(key, out var old)) CustomImages.Remove(CustomImages.DefaultDir, old);
            _settings.Save();
        }
        catch (Exception ex) { return source == null ? ex.Message : L.F("{0} can't be used: {1}", Path.GetFileName(source), ex.Message); }
        if (card.IsCar) await RefreshCardImageAsync(card);
        else foreach (var c in _stages.Where(c => StageImageKey(c) == key).ToList()) await RefreshCardImageAsync(c); // every variant shows it
        PictureChanged?.Invoke(card);
        return null;
    }

    /// <summary>Decodes a card's picture again (its livery or picture override changed).</summary>
    public async Task RefreshCardImageAsync(ContentCard card)
    {
        var ask = ++card.PictureAsk;
        card.CustomPath = CustomImageFor(card);
        Bitmap? bmp = null;
        if (_reader is { } r) bmp = await Task.Run(() => { try { return CardThumb(r, card, 360); } catch { return null; } });
        else if (card.CustomPath is { } custom) bmp = await LoadFileAsync(custom, 360);
        if (ask != card.PictureAsk) return; // asked for again meanwhile
        card.Bitmap = bmp;
        if (card == HomeCar) { HomeCarImage = null; await LoadHomeImageAsync(card); }
        else if (card == HomeStage) await LoadHomeImageAsync(card);
    }

    /// <summary>Any picture file decoded to a width (livery pictures the user picked); null when it can't be read.</summary>
    public static Task<Bitmap?> LoadFileAsync(string path, int width) => Task.Run(() =>
    {
        try { return FileThumb(path, width); }
        catch { return null; }
    });

    /// <summary>Shows a problem in the notice bar.</summary>
    public void ShowProblem(string title, string text) => Notice(title, text, done: true);

    /// <summary>Puts a car or stage on Home (and remembers it).</summary>
    public void Pick(ContentCard card)
    {
        if (card.IsCar)
        {
            if (HomeCar != null) HomeCar.IsPicked = false;
            HomeCar = card; HomeCarImage = null;
            _settings.HomeCar = card.Key;
        }
        else
        {
            if (HomeStage != null) HomeStage.IsPicked = false;
            HomeStage = card; HomeBackdrop = null;
            _settings.HomeStage = card.Key;
            _settings.RecentStages.RemoveAll(k => k == card.Key);
            _settings.RecentStages.Insert(0, card.Key);
            if (_settings.RecentStages.Count > 6) _settings.RecentStages.RemoveRange(6, _settings.RecentStages.Count - 6);
            FillRecents();
        }
        card.IsPicked = true;
        try { _settings.Save(); } catch { /* not worth interrupting a pick */ }
        _ = LoadHomeImageAsync(card);
    }

    void RestoreHome()
    {
        // A pick from a mod that is turned off now falls back to stock: Home only shows what the game has.
        HomeCar = _cars.FirstOrDefault(c => c.Key == _settings.HomeCar && c.Source.Enabled)
                  ?? _cars.FirstOrDefault(c => c.Source.IsStock && c.Image != null) ?? _cars.FirstOrDefault(c => c.Source.Enabled);
        HomeStage = _stages.FirstOrDefault(c => c.Key == _settings.HomeStage && c.Source.Enabled)
                    ?? _stages.FirstOrDefault(c => c.Source.IsStock && c.Image?.Kind == "Variant") ?? _stages.FirstOrDefault(c => c.Source.Enabled);
        HomeBackdrop = null; HomeCarImage = null;
        if (HomeCar != null) HomeCar.IsPicked = true;
        if (HomeStage != null) HomeStage.IsPicked = true;
        FillRecents();
    }

    void FillRecents()
    {
        RecentStages.Clear();
        var keys = _settings.RecentStages.ToList();
        if (HomeStage != null && !keys.Contains(HomeStage.Key)) keys.Insert(0, HomeStage.Key);
        foreach (var k in keys)
            if (_stages.FirstOrDefault(s => s.Key == k && s.Source.Enabled) is { } s) RecentStages.Add(s);
        // Fill up with stock stages so the row is never empty on a first start.
        foreach (var s in _stages.Where(s => s.Source.IsStock && s.Image?.Kind == "Variant"))
        {
            if (RecentStages.Count >= 6) break;
            if (!RecentStages.Contains(s)) RecentStages.Add(s);
        }
    }

    /// <summary>What a set of mods adds to the menus (for the mod inspector).</summary>
    /// <summary>Mod id → its check, from the last load (empty until one is done).</summary>
    public IReadOnlyDictionary<string, AcrLauncher.Content.ModCheck> Checks { get; private set; } = new Dictionary<string, AcrLauncher.Content.ModCheck>();

    public (int cars, int stages, Bitmap? image) AddedBy(IEnumerable<string> modIds)
    {
        var ids = modIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Of(ContentCard c) => c.Source.ModId != null && ids.Contains(c.Source.ModId);
        var img = _stages.Where(Of).Concat(_cars.Where(Of)).Select(c => c.Bitmap).FirstOrDefault(b => b != null);
        return (_cars.Count(Of), _stages.Count(Of), img);
    }

    /// <summary>
    /// Closes every container the reader holds open. Must run before mod files are moved: Windows will not
    /// move a file that is open.
    /// </summary>
    public async Task ReleaseFilesAsync()
    {
        // a load in progress keeps using its reader: let it finish first, or its reading fails half way and
        // the containers it opens after this are never closed
        while (Loading && _loadDone is { } loading) await loading.Task; // and the one asked for meanwhile, which starts at once
        await ReleaseCoreAsync();
    }

    TaskCompletionSource? _loadDone;

    async Task ReleaseCoreAsync()
    {
        _imagesCts?.Cancel();
        try { await _imagesTask; } catch { /* cancelled */ }
        _reader?.Dispose();
        _reader = null;
    }

    /// <summary>Brand logos by brand name, each looked up once (dropped when names change).</summary>
    readonly Dictionary<string, Task<BrandLogo>> _brandLogos = new(StringComparer.OrdinalIgnoreCase);

    async Task LoadCardLogosAsync(IReadOnlyList<ContentCard> cards)
    {
        foreach (var card in cards)
            card.Logo = await BrandLogoAsync(card.Car!.ManufacturerName);
    }

    async Task LoadGroupLogoAsync(CardGroup group, string brand) => group.Logo = await BrandLogoAsync(brand);

    Task<BrandLogo> BrandLogoAsync(string brand)
    {
        if (!_brandLogos.TryGetValue(brand, out var t)) _brandLogos[brand] = t = FindBrandLogoAsync(brand);
        return t;
    }

    async Task<BrandLogo> FindBrandLogoAsync(string brand)
    {
        // stock cars first: their logo is read from the game's own containers
        var cars = _cars.OrderBy(c => c.IsMod).ToList();
        async Task<Bitmap?> Game(IEnumerable<ContentCard> of)
        {
            foreach (var img in of.Select(c => c.GameCar!.BrandLogo).OfType<ContentImage>().DistinctBy(i => i.AssetPath))
                if (await LoadLogoAsync(img, 192) is { } bmp) return bmp;
            return null;
        }
        // the brand of that name first; a brand renamed to one nobody has a logo for keeps its own
        if (await Game(cars.Where(c => NamedContent.BrandOf(c.GameCar!).Equals(brand, StringComparison.OrdinalIgnoreCase))) is { } own) return new(own, null);
        if (BrandLogos.Find(brand) is { } shape) return new(null, shape);
        var shown = cars.Where(c => c.Car!.ManufacturerName.Equals(brand, StringComparison.OrdinalIgnoreCase)).ToList();
        if (await Game(shown) is { } renamed) return new(renamed, null);
        return new(null, shown.Select(c => BrandLogos.Find(c.GameCar!.Manufacturer)).FirstOrDefault(g => g != null));
    }

    void ApplyFilter()
    {
        bool Keep(ContentCard c) =>
            c.Source.Enabled &&
            (_source == "All" || (_source == "Mods") == c.IsMod) &&
            (!LibraryFavorites.Only || c.IsFavorite) &&
            TextSearch.Matches(c.SearchText, Search);
        var shown = (ShowCars ? _cars : _stages).Where(Keep).OrderBy(c => LibraryFavorites.First && !c.IsFavorite).ToList();
        _shown = shown.Count;
        // only the list on screen is filled: the others would make their cards too
        Items.Clear();
        if (CarsFlat) foreach (var c in shown) Items.Add(c);
        LibraryStageGroups.Clear();
        LibraryCarGroups.Clear();
        // grouped: the favorites in a group of their own above the main stages, brands or classes
        var rest = shown.Where(c => !LibraryFavorites.First || !c.IsFavorite).ToList();
        if (!ShowCars)
        {
            if (rest.Count < shown.Count)
                LibraryStageGroups.Add(new StageGroup { Name = L.T("Favorites"), Variants = shown.Where(c => c.IsFavorite).ToList() });
            foreach (var g in GroupStages(rest)) LibraryStageGroups.Add(g);
        }
        if (CarsGrouped && rest.Count < shown.Count)
            LibraryCarGroups.Add(new CardGroup { Name = L.T("Favorites"), Cards = shown.Where(c => c.IsFavorite).OrderBy(c => c.Title).ToList() });
        if (ShowCars && _carGroups == "Brand")
            foreach (var g in rest.GroupBy(c => c.Car?.ManufacturerName is { Length: > 0 } b ? b : c.Car?.Manufacturer ?? "")
                         .OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
            {
                var group = new CardGroup { Name = g.Key == "" ? L.T("Other") : g.Key, Cards = g.OrderBy(c => c.Title).ToList() };
                LibraryCarGroups.Add(group);
                _ = LoadGroupLogoAsync(group, g.Key);
            }
        else if (ShowCars && _carGroups == "Class")
            // the game's class order (DT_CarsClasses); a mod's own classes after, by name
            foreach (var g in rest.GroupBy(c => c.Car?.ClassName is { Length: > 0 } n ? n : c.Car?.Class ?? "")
                         .OrderBy(g => g.Min(c => c.Car?.ClassOrder ?? int.MaxValue)).ThenBy(g => g.Key))
                LibraryCarGroups.Add(new CardGroup { Name = g.Key == "" ? L.T("Other") : g.Key, Cards = g.OrderBy(c => c.Title).ToList() });
        Raise(nameof(CountText)); Raise(nameof(DisabledText)); Raise(nameof(HasDisabled)); Raise(nameof(LibraryFavorites));
        CarFavorites.Refresh(); StageFavorites.Refresh();
        Raise(nameof(CarsFlat)); Raise(nameof(CarsGrouped));
    }
}
