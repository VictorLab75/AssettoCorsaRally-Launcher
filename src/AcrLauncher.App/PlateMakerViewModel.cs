using System.Windows.Input;
using AcrLauncher.Core;
using Avalonia.Media.Imaging;

namespace AcrLauncher.App;

/// <summary>A design on offer, drawn small.</summary>
public sealed class PlateThumb(string key, string name, Action pick) : Observable
{
    public string Key => key;
    public string Name => name;
    public Bitmap? Picture { get; internal set { var old = field; field = value; Raise(); PresentationDrawing.Drop(old, value); } }
    public bool IsPicked { get; internal set { field = value; Raise(); } }
    public ICommand Pick => new Command(pick);
}

/// <summary>Three colours on offer.</summary>
public sealed record PlateSwatch(PlateColours Colours, ICommand Pick);

/// <summary>The rally plate drawn by the launcher: its design, words and colours are tried here, and nothing is written until it is validated.</summary>
public sealed class PlateMakerViewModel : Observable
{
    readonly PresentationViewModel _owner;
    readonly PresentationProject _p;
    readonly PlateSettings _s;
    readonly Func<byte[], Task> _validate;
    PlateFacts _facts = new();
    string? _known;
    int _turn;

    internal PlateMakerViewModel(PresentationViewModel owner, Func<byte[], Task> validate)
    {
        (_owner, _p, _validate) = (owner, owner.Project!, validate);
        _s = _p.Plate ?? new PlateSettings();
    }

    // --- words ---

    public string Name { get => _s.Name ?? ""; set { if (value != Name) Set(() => _s.Name = string.IsNullOrWhiteSpace(value) ? null : value); } }
    public string NameHint => _p.Name;
    public string Top { get => _s.Top ?? "Rally"; set { if (value != Top) Set(() => _s.Top = value ?? ""); } }

    // --- colours ---

    public IReadOnlyList<PlateSwatch> Swatches { get; private set { field = value; Raise(); } } = [];
    PlateColours Colours => _s.Colours ?? PlateRules.ColoursFor(_p.Country, _p.Region)[0];
    string? _main, _second, _accent; // what is typed, while it isn't a colour yet
    public string Main { get => _main ?? Colours.Main; set => Colour(value, ref _main, Main, (c, v) => c with { Main = v }); }
    public string Second { get => _second ?? Colours.Second; set => Colour(value, ref _second, Second, (c, v) => c with { Second = v }); }
    public string Accent { get => _accent ?? Colours.Accent; set => Colour(value, ref _accent, Accent, (c, v) => c with { Accent = v }); }
    public string MainShown => Colours.Main;
    public string SecondShown => Colours.Second;
    public string AccentShown => Colours.Accent;
    /// <summary>These are painted in the colours of the water and the night.</summary>
    public bool HasColours => Design is not ("lake" or "lights");
    public bool NoColours => !HasColours;

    void Colour(string? value, ref string? typed, string now, Func<PlateColours, string, PlateColours> with)
    {
        if (value == now) return;
        var v = (value ?? "").Trim().ToUpperInvariant();
        if (v.Length == 6 && v[0] != '#') v = "#" + v;
        if (!PlateColours.IsColour(v)) { typed = value; return; }
        typed = null;
        Set(() => _s.Colours = with(Colours, v));
    }
    void Use(PlateColours c) { _main = _second = _accent = null; Set(() => _s.Colours = c); }

    // --- designs ---

    public IReadOnlyList<PlateThumb> Designs { get; private set { field = value; Raise(); } } = [];
    string Design => Designs.Any(d => d.Key == _s.Design) ? _s.Design : Designs.FirstOrDefault()?.Key ?? "";
    void Use(string design) => Set(() => _s.Design = design);

    /// <summary>The next design; after the last one, the first again in the next colours.</summary>
    public ICommand Another => new Command(() =>
    {
        if (Designs.Count == 0) return;
        var i = Designs.ToList().FindIndex(d => d.Key == Design) + 1;
        if (i < Designs.Count) { Use(Designs[i].Key); return; }
        var all = Swatches.Select(s => s.Colours).ToList();
        _s.Design = Designs[0].Key;
        Use(all[(all.IndexOf(Colours) + 1) % all.Count]);
    });

    string PictureFile => Path.Combine(_p.Dir, "plate_picture.png");
    public bool HasPicture => _s.Picture && File.Exists(PictureFile);
    public ICommand ChoosePicture => new Command(() => _ = ChoosePictureAsync());
    async Task ChoosePictureAsync()
    {
        if (_owner.PickPicture == null || await _owner.PickPicture(L.T("Picture on the plate")) is not { } f) return;
        _owner.Try(() =>
        {
            using (var b = new Bitmap(f)) b.Save(PictureFile);
            _s.Picture = true;
            _s.Design = "picture";
            _known = null;
            Set(() => { });
            Look();
        });
    }
    public ICommand RemovePicture => new Command(() => { _s.Picture = false; _known = null; Set(() => { }); Look(); });

    // --- drawing ---

    public Bitmap? Preview { get; private set { var old = field; field = value; Raise(); PresentationDrawing.Drop(old, value); } }

    void Set(Action a)
    {
        a();
        _p.Plate = _s;
        _owner.SaveSoon();
        Again();
    }

    void Again()
    {
        foreach (var d in Designs) d.IsPicked = d.Key == Design;
        foreach (var n in new[] { nameof(Name), nameof(NameHint), nameof(Top), nameof(Main), nameof(Second), nameof(Accent), nameof(MainShown), nameof(SecondShown), nameof(AccentShown), nameof(HasColours), nameof(NoColours), nameof(HasPicture) }) Raise(n);
        _ = DrawAsync();
    }

    /// <summary>Reads the stage again when its place, its road or its landscapes changed.</summary>
    internal void Look()
    {
        var now = string.Join("|", [_p.Name, _p.Country, _p.Region, _p.Surface, _p.Latitude, .. _p.Landscape, .. _p.Roads.Select(r => r.GetHashCode()), .. _p.Variants.Select(v => $"{v.Road} {v.FromKm} {v.ToKm} {v.Reverse}"), HasPicture]);
        if (now == _known) return;
        _known = now;
        _facts = PlateRules.FactsOf(_p);
        var names = PlateRules.Designs.ToDictionary(d => d.Key, d => d.Name);
        Designs = PlateRules.DesignsFor(_facts, HasPicture).Select(k => new PlateThumb(k, L.T(names[k]), () => Use(k))).ToList();
        Swatches = PlateRules.ColoursFor(_p.Country, _p.Region).Select(c => new PlateSwatch(c, new Command(() => Use(c)))).ToList();
        Again();
    }

    PlateText Text(string design) => new(design, Name == "" ? _p.Name : Name, Top, Colours, design == "picture" ? PictureFile : null);

    async Task DrawAsync()
    {
        var turn = ++_turn;
        var f = _facts;
        static Bitmap Of(byte[] png) => new(new MemoryStream(png));
        try
        {
            await Task.Delay(200); // until the typing stops
            if (turn != _turn) return;
            var main = Text(Design);
            var b = await Task.Run(() => Of(PlateMaker.Png(f, main, 2)));
            if (turn != _turn) return;
            Preview = b;
            foreach (var d in Designs)
            {
                var t = Text(d.Key);
                var small = await Task.Run(() => Of(PlateMaker.Png(f, t, 0.75f)));
                if (turn != _turn) return;
                d.Picture = small;
            }
        }
        catch (Exception e) { _owner.Status = L.F("Error: {0}", e.Message); }
    }

    public bool Busy { get; private set { field = value; Raise(); Raise(nameof(NotBusy)); } }
    public bool NotBusy => !Busy;
    /// <summary>The plate is good: it is saved, and the gantry and the stickers are made from it.</summary>
    public ICommand Validate => new Command(() => _ = ValidateAsync());
    internal async Task ValidateAsync()
    {
        if (Busy || Designs.Count == 0) return;
        Busy = true;
        try
        {
            (_s.Design, _s.Colours) = (Design, Colours);
            _p.Plate = _s;
            var (f, t) = (_facts, Text(Design));
            var png = await Task.Run(() => PlateMaker.Png(f, t, 4));
            if (_owner.Project != _p) return; // another project was opened meanwhile: the plate isn't that one's
            await _validate(png);
        }
        catch (Exception e) { _owner.Status = L.F("Error: {0}", e.Message); }
        finally { Busy = false; }
    }
}
