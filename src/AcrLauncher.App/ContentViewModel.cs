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
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    public required string Details { get; init; }
    public required ContentSource Source { get; init; }
    public ContentImage? Image { get; init; }
    public required ICommand Pick { get; init; }
    public string SearchText => $"{Title} {Subtitle} {Details} {Source}";
    /// <summary>Saved in settings to find the same card again: "row@mod id" ("row@stock").</summary>
    public string Key => $"{Row}@{Source.ModId ?? "stock"}";

    public string SourceText => Source.IsStock ? "Stock" : Source.ModId!.Split('/')[0];
    public string SourceTip => Source.IsStock ? "Stock game content" :
        $"From mod {Source.ModId}{(Source.Enabled ? "" : " (disabled: not in the game right now)")}";
    public bool IsMod => !Source.IsStock;
    public bool IsDisabled => !Source.Enabled;
    public double CardOpacity => Source.Enabled ? 1.0 : 0.55;
    public IBrush BadgeBrush => IsMod ? new SolidColorBrush(Color.Parse("#F2A53A")) : new SolidColorBrush(Color.Parse("#99000000"));
    public IBrush BadgeText => IsMod ? new SolidColorBrush(Color.Parse("#17120A")) : new SolidColorBrush(Color.Parse("#D6D8DC"));
    public Stretch ImageStretch => IsCar ? Stretch.Uniform : Stretch.UniformToFill;

    /// <summary>The decoded PNG in the image cache, once loaded (used to decode larger copies for Home).</summary>
    public string? PngPath { get; set; }
    public Bitmap? Bitmap { get; set { field = value; Raise(); Raise(nameof(NoImage)); } }
    public bool NoImage => Bitmap == null;
    public bool IsPicked { get; set { field = value; Raise(); } }
}

public sealed class ContentViewModel : Observable
{
    readonly Func<GameInstall?> _game;
    readonly LauncherSettings _settings;
    ContentReader? _reader;
    List<ContentCard> _cars = [], _stages = [];
    CancellationTokenSource? _imagesCts;
    Task _imagesTask = Task.CompletedTask;

    /// <summary>The cards on screen in the library (cars or stages, filtered).</summary>
    public ObservableCollection<ContentCard> Items { get; } = [];
    public IReadOnlyList<ContentCard> AllCars => _cars;
    public IReadOnlyList<ContentCard> AllStages => _stages;
    public ObservableCollection<ContentCard> RecentStages { get; } = [];

    /// <summary>Raised on the UI thread when a load finished (cards may now be counted per mod).</summary>
    public event Action? Loaded;

    public string Status { get; set { field = value; Raise(); } } = "Not loaded yet.";
    public bool Loading { get; set { field = value; Raise(); Raise(nameof(NotLoading)); } }
    public bool NotLoading => !Loading;
    public bool NeedsSetup { get; set { field = value; Raise(); } }

    public string UsmapSetting { get; set { field = value; Raise(); } }
    public string OodleSetting { get; set { field = value; Raise(); } }

    public string Search { get; set { field = value; Raise(); ApplyFilter(); } } = "";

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
    public string KindTitle => ShowCars ? "Cars" : "Stages";
    public string SearchHint => ShowCars ? "Search cars" : "Search stages";
    public string CountText => $"{Items.Count} shown";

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
    public Bitmap? HomeBackdrop { get; private set { field = value; Raise(); } }
    public Bitmap? HomeCarImage { get; private set { field = value; Raise(); } }

    public ContentViewModel(Func<GameInstall?> game, LauncherSettings settings)
    {
        _game = game;
        _settings = settings;
        UsmapSetting = settings.Usmap ?? "";
        OodleSetting = settings.OodleDll ?? "";
        MappingsToolSetting = settings.MappingsTool ?? "";
    }

    // --- make mappings with acr-mappings ---
    public string MappingsToolSetting { get; set { field = value; Raise(); Raise(nameof(ToolFoundText)); } } = "";
    public string ToolFoundText
    {
        get
        {
            var probe = new LauncherSettings { MappingsTool = MappingsToolSetting.Trim().Trim('"') is { Length: > 0 } t ? t : null };
            return MappingsMaker.FindTool(probe) is { } f ? "Using " + f : "acr-mappings.exe not found: set its path above.";
        }
    }
    public bool AllowBuildMismatch { get; set { field = value; Raise(); } }
    public bool ConfirmMake { get; set { field = value; Raise(); Raise(nameof(ShowMakeButton)); } }
    public bool MakingMappings { get; set { field = value; Raise(); Raise(nameof(ShowMakeButton)); } }
    public bool ShowMakeButton => !ConfirmMake && !MakingMappings;
    public string MakeLog { get; set { field = value; Raise(); } } = "";
    CancellationTokenSource? _makeCts;

    public void AskMake() => ConfirmMake = true;
    public void CancelMake() { ConfirmMake = false; _makeCts?.Cancel(); }
    public ICommand AskMakeCommand => new Command(AskMake);
    public ICommand CancelMakeCommand => new Command(CancelMake);
    public ICommand MakeCommand => new Command(() => _ = MakeMappingsAsync());

    public async Task MakeMappingsAsync()
    {
        ConfirmMake = false;
        var game = _game();
        if (game == null || MakingMappings) return;
        _settings.MappingsTool = MappingsToolSetting.Trim().Trim('"') is { Length: > 0 } t ? t : null;
        var tool = MappingsMaker.FindTool(_settings);
        if (tool == null) { MakeLog = "acr-mappings.exe not found: set its path above."; return; }
        try { _settings.Save(); } catch { /* the path is still used for this run */ }

        MakingMappings = true;
        _makeCts = new CancellationTokenSource();
        try
        {
            await ReleaseFilesAsync(); // reopened by the reload below
            var r = await MappingsMaker.MakeAsync(game, _settings, tool,
                m => Dispatcher.UIThread.Post(() => MakeLog = m), force: true,
                allowBuildMismatch: AllowBuildMismatch, ct: _makeCts.Token);
            MakeLog = r.Message;
            UsmapSetting = _settings.Usmap ?? ""; OodleSetting = _settings.OodleDll ?? "";
        }
        finally { MakingMappings = false; }
        _ = LoadAsync();
    }

    /// <summary>"Find again": forget the saved paths and search this PC again.</summary>
    public void FindAgain()
    {
        _settings.Usmap = null;
        _settings.OodleDll = null;
        _ = LoadAsync();
    }

    public void SaveSetup()
    {
        _settings.Usmap = string.IsNullOrWhiteSpace(UsmapSetting) ? null : UsmapSetting.Trim().Trim('"');
        _settings.OodleDll = string.IsNullOrWhiteSpace(OodleSetting) ? null : OodleSetting.Trim().Trim('"');
        try { _settings.Save(); } catch (Exception ex) { Status = "Could not save settings: " + ex.Message; return; }
        _ = LoadAsync();
    }

    /// <summary>Reads stock + every mod (enabled or not). Safe to call again after mods change.</summary>
    public async Task LoadAsync()
    {
        if (Loading) return;
        var game = _game();
        if (game == null) { Status = "Game not found."; return; }
        Loading = true;
        try
        {
            await ReleaseFilesAsync();
            void Report(string m) => Dispatcher.UIThread.Post(() => Status = m);

            // Use the saved mappings + Oodle if they still read this build; otherwise find them on this PC.
            var usmap = ContentReader.ResolveUsmap(_settings.Usmap, game.BuildId);
            var oodle = _settings.OodleDll;
            ContentReader? reader = null;
            if (usmap != null && oodle != null && File.Exists(oodle))
            {
                var r = new ContentReader(game, usmap, oodle, ContentPaths.ImageCache);
                if ((await Task.Run(r.CheckStock)).ok) reader = r;
                else { r.Dispose(); Report("Saved mappings do not read this build (game updated?); searching…"); }
            }
            if (reader == null)
            {
                var found = await Task.Run(() => ToolsLocator.Discover(game, _settings, Report, ignoreSettings: usmap != null));
                UsmapSetting = _settings.Usmap ?? ""; OodleSetting = _settings.OodleDll ?? "";
                if (!found.Ok)
                {
                    NeedsSetup = true;
                    Status = found.Log.LastOrDefault() ?? "Mappings / Oodle not found.";
                    return;
                }
                reader = new ContentReader(game, found.Usmap!, found.Oodle!, ContentPaths.ImageCache);
            }
            NeedsSetup = false;
            _reader = reader;
            var mods = ModScanner.ScanAll(game);
            var cat = await Task.Run(() => reader.Read(mods, Report));

            _cars = cat.Cars.Select(c => Card(true, c.Row, c.Name,
                $"{c.Manufacturer} · {c.Class}{(c.Year is { } y ? $" · {y}" : "")}", c.Row, c.Source,
                c.Images.FirstOrDefault(i => i.Kind == "Car") ?? c.Images.FirstOrDefault())).ToList();
            _stages = cat.Stages.Select(s => Card(false, s.Row, s.StageName,
                $"{s.TrackName}{(s.LengthKm is { } k ? $" · {k:0.0} km" : "")}{(s.Surface != "" ? " · " + s.Surface : "")}",
                s.Row, s.Source,
                s.Images.FirstOrDefault(i => i.Kind == "Variant") ?? s.Images.FirstOrDefault(i => i.Kind == "Lobby"))).ToList();
            Raise(nameof(AllCars)); Raise(nameof(AllStages));
            RestoreHome();
            ApplyFilter();

            var notes = cat.RowConflicts.Select(kv => $"{kv.Key} added by {string.Join(" and ", kv.Value)}")
                .Concat(cat.Problems).ToList();
            Status = $"{_cars.Count} cars ({_cars.Count(c => c.IsMod)} from mods), {_stages.Count} stages ({_stages.Count(c => c.IsMod)} from mods)." +
                     (notes.Count > 0 ? "  ! " + string.Join("; ", notes) : "");
            Loaded?.Invoke();

            // Home picks first, so the backdrop shows before the rest of the cards.
            var order = new[] { HomeStage, HomeCar }.OfType<ContentCard>()
                .Concat(_cars).Concat(_stages).Distinct().ToList();
            _imagesCts = new CancellationTokenSource();
            _imagesTask = LoadImagesAsync(reader, order, _imagesCts.Token);
        }
        catch (Exception ex) { Status = "Could not read content: " + ex.Message; }
        finally { Loading = false; }
    }

    ContentCard Card(bool isCar, string row, string title, string sub, string details, ContentSource src, ContentImage? img)
    {
        ContentCard? card = null;
        card = new ContentCard
        {
            IsCar = isCar, Row = row, Title = title, Subtitle = sub, Details = details, Source = src, Image = img,
            Pick = new Command(() => Pick(card!)),
        };
        return card;
    }

    async Task LoadImagesAsync(ContentReader reader, List<ContentCard> cards, CancellationToken ct)
    {
        foreach (var card in cards)
        {
            if (ct.IsCancellationRequested) return;
            if (card.Image == null) continue;
            var (png, bmp) = await Task.Run(() =>
            {
                var p = reader.GetPng(card.Image, out _);
                if (p == null) return ((string?)null, (Bitmap?)null);
                using var fs = File.OpenRead(p);
                return (p, Bitmap.DecodeToWidth(fs, 360));
            }, ct).ContinueWith(t => t.IsCompletedSuccessfully ? t.Result : ((string?)null, (Bitmap?)null));
            if (ct.IsCancellationRequested) return;
            card.PngPath = png;
            card.Bitmap = bmp;
            if (card == HomeStage || card == HomeCar) await LoadHomeImageAsync(card);
        }
    }

    /// <summary>Home shows the stage full size (backdrop) and the car larger than the cards.</summary>
    async Task LoadHomeImageAsync(ContentCard card)
    {
        var png = card.PngPath;
        if (png == null && card.Image != null && _reader is { } r)
            png = await Task.Run(() => { try { return r.GetPng(card.Image, out _); } catch { return null; } });
        if (png == null) return;
        card.PngPath = png;
        var bmp = await Task.Run(() =>
        {
            try { using var fs = File.OpenRead(png); return card.IsCar ? Bitmap.DecodeToWidth(fs, 1000) : new Bitmap(fs); }
            catch { return null; }
        });
        if (card.IsCar && card == HomeCar) HomeCarImage = bmp;
        if (!card.IsCar && card == HomeStage) HomeBackdrop = bmp;
    }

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
        HomeCar = _cars.FirstOrDefault(c => c.Key == _settings.HomeCar)
                  ?? _cars.FirstOrDefault(c => c.Source.IsStock && c.Image != null) ?? _cars.FirstOrDefault();
        HomeStage = _stages.FirstOrDefault(c => c.Key == _settings.HomeStage)
                    ?? _stages.FirstOrDefault(c => c.Source.IsStock && c.Image?.Kind == "Variant") ?? _stages.FirstOrDefault();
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
            if (_stages.FirstOrDefault(s => s.Key == k) is { } s) RecentStages.Add(s);
        // Fill up with stock stages so the row is never empty on a first start.
        foreach (var s in _stages.Where(s => s.Source.IsStock && s.Image?.Kind == "Variant"))
        {
            if (RecentStages.Count >= 6) break;
            if (!RecentStages.Contains(s)) RecentStages.Add(s);
        }
    }

    /// <summary>What a set of mods adds to the menus (for the mod inspector).</summary>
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
        _imagesCts?.Cancel();
        try { await _imagesTask; } catch { /* cancelled */ }
        _reader?.Dispose();
        _reader = null;
    }

    void ApplyFilter()
    {
        bool Keep(ContentCard c) =>
            (_source == "All" || (_source == "Mods") == c.IsMod) &&
            (Search.Length == 0 || c.SearchText.Contains(Search, StringComparison.OrdinalIgnoreCase));
        Items.Clear();
        foreach (var c in (ShowCars ? _cars : _stages).Where(Keep)) Items.Add(c);
        Raise(nameof(CountText));
    }
}
