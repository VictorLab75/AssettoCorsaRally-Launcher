using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using AcrLauncher.Content;
using AcrLauncher.Core;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace AcrLauncher.App;

/// <summary>A project on the page's project list.</summary>
public sealed record PresentationChoice(PresentationProject Project)
{
    public override string ToString() => Project.Name;
}

/// <summary>A line of a part's checks: what is right, or what to change.</summary>
public sealed record PresentationCheck(bool Ok, string Text)
{
    public bool Bad => !Ok;
}

/// <summary>A part of the presentation, on the list at the left.</summary>
public abstract class PresentationPart : Observable
{
    protected PresentationPart(PresentationViewModel owner, string title) { Owner = owner; Title = title; }
    protected PresentationViewModel Owner { get; }
    public string Title { get; }
    /// <summary>Its size, or what it holds.</summary>
    public string Sub { get; protected set { field = value; Raise(); } } = "";
    public bool IsPicked { get; set { field = value; Raise(); } }
    public ICommand Pick => new Command(() => Owner.Part = this);
    /// <summary>Counted in "n of m ready".</summary>
    public bool IsReady { get; protected set { field = value; Raise(); Raise(nameof(StateText)); Owner.CountReady(); } }
    /// <summary>Both at once, only when something changed.</summary>
    protected void State(bool ready, bool look) { if (NeedsLook != look) NeedsLook = look; if (IsReady != ready) IsReady = ready; }
    public bool NeedsLook { get; protected set { field = value; Raise(); Raise(nameof(StateText)); } }
    public string StateText => IsReady ? L.T("Ready") : NeedsLook ? L.T("To check") : L.T("To do");
    /// <summary>Looks at its files again (they may have been saved from another program).</summary>
    internal abstract void Look();
}

/// <summary>A picture made from a template: gantry, plate, stickers, livery icon.</summary>
public sealed class PresentationArt : PresentationPart
{
    public sealed record Slot(string Key, int W, int H, bool Transparent);

    readonly Slot _slot;
    DateTime? _seen = DateTime.MinValue;
    int _turn;

    public PresentationArt(PresentationViewModel owner, string title, string help, Slot slot) : base(owner, title)
    {
        _slot = slot;
        Help = help;
        Sub = $"{slot.W} x {slot.H}";
        if (IsPlate) Maker = new PlateMakerViewModel(owner, SaveMadeAsync);
    }

    public string Help { get; }
    /// <summary>The plate only: the launcher can draw it.</summary>
    public PlateMakerViewModel? Maker { get; }
    public bool HasMaker => Maker != null;
    public string File => Path.Combine(Owner.Project!.Dir, _slot.Key + ".png");
    string FileName => _slot.Key + ".png";
    string Work => Path.Combine(Owner.Project!.Dir, _slot.Key + ".psd");
    string Template(string ext) => Path.Combine(PresentationViewModel.KitDir, _slot.Key + "_template" + ext);

    /// <summary>The picture where the game shows it.</summary>
    public Bitmap? Shown { get; private set { var old = field; field = value; Raise(); PresentationDrawing.Drop(old, value); } }
    /// <summary>The picture as it is (null when it is shown as it is already).</summary>
    public Bitmap? Flat { get; private set { var old = field; field = value; Raise(); Raise(nameof(HasFlat)); PresentationDrawing.Drop(old, value); } }
    public bool HasFlat => Flat != null;
    public bool HasFile { get; private set { field = value; Raise(); Raise(nameof(PreviewTitle)); } }
    public string PreviewTitle => HasFile ? L.T("YOUR PICTURE") : L.T("THE TEMPLATE");
    public IReadOnlyList<PresentationCheck> Checks { get; private set { field = value; Raise(); } } = [];
    public string SaveHint => L.F("Save your picture as {0} in the project's folder: it shows here by itself.", FileName);
    /// <summary>The right shape at another size.</summary>
    public bool CanResize { get; private set { field = value; Raise(); } }
    public bool IsSticker => _slot.Key.StartsWith("sticker", StringComparison.Ordinal);
    public bool IsIcon => _slot.Key == "livery_icon";
    public bool IsWide => _slot.Key == "sticker_wide";
    public bool IsPlate => _slot.Key == "plate";
    public bool IsGantry => _slot.Key == "gantry";
    public bool FromPlate => IsSticker || IsGantry;
    public string HelpMore => IsPlate ? L.T("The outline's colour is yours to change; keep its width. Choose a larger picture of the same shape if you have one: the stickers and the gantry made from it will be sharper.") : "";
    public bool HasHelpMore => HelpMore != "";

    public ICommand OpenTemplate => new Command(() => Owner.Try(() =>
    {
        if (!System.IO.File.Exists(Work)) System.IO.File.Copy(Template(".psd"), Work);
        Shell.Open(Work);
        Owner.Status = L.F("{0} is open in your image program. Its GUIDE layers are only there to help: hide them before you export.", Path.GetFileName(Work));
    }));

    public ICommand OpenGuide => new Command(() => Owner.Guide = PresentationGuide.Gantry());

    public ICommand Choose => new Command(() => _ = ChooseAsync());
    async Task ChooseAsync()
    {
        if (Owner.PickPicture == null || await Owner.PickPicture(L.F("Picture for: {0}", Title)) is not { } f) return;
        Owner.Try(() =>
        {
            using var b = new Bitmap(f);
            if (IsPlate && Larger(b)) Shrink(b); else Put(b);
        });
    }

    string Large => Path.Combine(Owner.Project!.Dir, "plate_large.png");
    bool Larger(Bitmap b) => b.PixelSize.Width > _slot.W * 1.1 && Math.Abs((double)b.PixelSize.Width / b.PixelSize.Height * _slot.H / _slot.W - 1) < 0.02;

    /// <summary>The plate at the game's size; the large one is kept beside it, for the stickers and the gantry.</summary>
    void Shrink(Bitmap b)
    {
        if (!IsMade) Owner.Keep(Large);
        b.Save(Large);
        using var r = PresentationDrawing.Resize(b, _slot.W, _slot.H);
        Put(r);
    }

    /// <summary>The best picture of the plate: the large one, unless the plate was changed after it.</summary>
    static string? PlateOf(PresentationProject p)
    {
        string f = Path.Combine(p.Dir, "plate.png"), large = Path.Combine(p.Dir, "plate_large.png");
        if (!System.IO.File.Exists(f)) return null;
        return System.IO.File.Exists(large) && (System.IO.File.GetLastWriteTimeUtc(f) - System.IO.File.GetLastWriteTimeUtc(large)).Duration() < TimeSpan.FromSeconds(20) ? large : f;
    }

    /// <summary>A plate the launcher drew and the author validated.</summary>
    async Task SaveMadeAsync(byte[] png)
    {
        var p = Owner.Project!;
        using (var b = new Bitmap(new MemoryStream(png))) Shrink(b);
        p.Made[_slot.Key] = System.IO.File.GetLastWriteTimeUtc(File).Ticks;
        p.Save();
        await ValidateAsync();
    }

    /// <summary>The plate is good as it is (drawn here, or the author's own): the gantry and the stickers are made from it.</summary>
    public ICommand Validate => new Command(() => _ = ValidateAsync());
    public bool CanValidate => IsPlate && IsReady && NotMaking;
    async Task ValidateAsync()
    {
        if (Making) return;
        Making = true;
        try { await Owner.MakeAll(); }
        finally { Making = false; }
    }

    void Put(Bitmap b)
    {
        if (!IsMade) Owner.Keep(File);
        b.Save(File);
        Look();
    }

    /// <summary>The picture is one the launcher made, not changed since.</summary>
    public bool IsMade => System.IO.File.Exists(File) && Owner.Project!.Made.TryGetValue(_slot.Key, out var t) && t == System.IO.File.GetLastWriteTimeUtc(File).Ticks;
    public bool CanSwap => (IsGantry || IsWide && !_band) && IsMade;

    public ICommand Resize => new Command(() => Owner.Try(() =>
    {
        using var b = new Bitmap(new MemoryStream(System.IO.File.ReadAllBytes(File)));
        if (IsPlate) { Shrink(b); return; }
        using var r = PresentationDrawing.Resize(b, _slot.W, _slot.H);
        Put(r);
    }));

    bool _swap, _band;
    public bool Making { get; private set { field = value; Raise(); Raise(nameof(NotMaking)); Raise(nameof(CanValidate)); } }
    public bool NotMaking => !Making;
    public ICommand MakeFromPlate => new Command(() => _ = MakeAsync(false, false));
    public ICommand SwapColours => new Command(() => _ = MakeAsync(!_swap, false));
    /// <summary>The wide sticker as a band of the plate instead of its name.</summary>
    public ICommand MakeBand => new Command(() => _ = MakeAsync(false, true));
    public string StickerText
    {
        get => Owner.Project!.StickerText;
        set { if (value == Owner.Project!.StickerText) return; Owner.Project.StickerText = value ?? ""; Raise(); Owner.SaveSoon(); }
    }
    public string StickerTextHint => StickerName(Owner.Project!);
    /// <summary>What the wide sticker says when nothing is typed: the words of the plate drawn here, or the project's name.</summary>
    static string StickerName(PresentationProject p)
    {
        var plate = Path.Combine(p.Dir, "plate.png");
        var drawn = p.Plate != null && p.Made.TryGetValue("plate", out var t) && System.IO.File.Exists(plate) && System.IO.File.GetLastWriteTimeUtc(plate).Ticks == t;
        return drawn ? $"{p.Plate!.Top ?? "Rally"} {p.Plate.Name ?? p.Name}".Trim() : p.Name;
    }

    /// <summary>Made again as it was made last (its colours swapped or not).</summary>
    internal Task<bool> MakeAgain() => MakeAsync(_swap, _band);

    async Task<bool> MakeAsync(bool swap, bool band)
    {
        var p = Owner.Project!;
        if (Making) return false;
        if (PlateOf(p) is not { } plate) { Owner.Status = L.T("Make the rally plate first."); return false; }
        Making = true;
        try
        {
            var name = p.StickerText.Trim() is { Length: > 0 } t ? t : StickerName(p);
            string file = File, kit = PresentationViewModel.KitDir;
            var made = IsMade;
            await Task.Run(() =>
            {
                using var b = new Bitmap(new MemoryStream(System.IO.File.ReadAllBytes(plate)));
                using var s = IsGantry ? Arch(b) : !IsWide ? PresentationDrawing.RoundSticker(b, _slot.W, _slot.H)
                    : band ? PresentationDrawing.BandSticker(b, _slot.W, _slot.H) : PresentationDrawing.NameSticker(b, _slot.W, _slot.H, name, swap);
                if (!made) Owner.Keep(file);
                s.Save(file);

                Bitmap Arch(Bitmap from)
                {
                    using var blank = new Bitmap(Template(".png"));
                    using var bands = new Bitmap(Path.Combine(kit, "gantry_colours.png"));
                    return PresentationDrawing.Gantry(from, Pixels.Of(blank), Pixels.Of(bands), swap).ToBitmap();
                }
            });
            (_swap, _band) = (swap, band);
            p.Made[_slot.Key] = System.IO.File.GetLastWriteTimeUtc(file).Ticks;
            p.Save();
            Owner.Status = "";
            if (Owner.Project == p) Look();
            return true;
        }
        catch (Exception e) { Owner.Status = L.F("Error: {0}", e.Message); return false; }
        finally { Making = false; Raise(nameof(CanSwap)); }
    }

    /// <summary>The band of light every livery icon of the game has at its top.</summary>
    public ICommand AddShine => new Command(() => Owner.Try(() =>
    {
        if (!System.IO.File.Exists(File)) { Owner.Status = L.T("Choose a picture first."); return; }
        using var b = new Bitmap(File);
        using var shine = new Bitmap(Path.Combine(PresentationViewModel.KitDir, "shine_48.png"));
        using var r = new RenderTargetBitmap(new Avalonia.PixelSize(48, 48), new Avalonia.Vector(96, 96));
        using (var c = r.CreateDrawingContext())
        using (c.PushRenderOptions(new Avalonia.Media.RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
        {
            c.DrawImage(b, new Avalonia.Rect(b.Size), new Avalonia.Rect(0, 0, 48, 48));
            c.DrawImage(shine, new Avalonia.Rect(0, 0, 48, 48));
        }
        Put(r);
    }));

    public ICommand CopyPrompt => new Command(() => Owner.Copy("""
        Make a livery icon for a rally game menu from the attached pictures of my car.

        - Main colours: [for example #123A8C, white, red]
        - What people recognise the livery by: [for example three diagonal stripes, a yellow curve]

        Rules: a flat, square, abstract picture of the livery's colours, full-bleed main colour plus 1 to 3 simple shapes
        (stripes, blocks, a curve). It is not a drawing of the car. No text, no small detail, no brand logos, no gradient, no
        rounded corners, no transparency, no shine, no frame. It must be readable at 48 x 48 pixels. Give me 3 versions, square.
        """));

    internal override void Look()
    {
        if (IsPicked) Maker?.Look();
        if (IsWide) Raise(nameof(StickerTextHint));
        var file = File;
        DateTime? time = System.IO.File.Exists(file) ? System.IO.File.GetLastWriteTimeUtc(file) : null;
        if (time == _seen) return;
        _seen = time;
        _ = LoadAsync(file, time != null, ++_turn);
    }

    async Task LoadAsync(string file, bool mine, int turn)
    {
        try
        {
            // another program may still be writing it
            Bitmap? b = null;
            for (var i = 0; b == null; i++)
                try { var bytes = await System.IO.File.ReadAllBytesAsync(mine ? file : Template(".png")); b = await Task.Run(() => new Bitmap(new MemoryStream(bytes))); }
                catch (Exception) when (i < 4 && mine) { await Task.Delay(400); }
            var (px, checks) = await Task.Run(() => { var p = Pixels.Of(b); return (p, mine ? Check(p) : []); });
            if (turn != _turn) return;
            Bitmap shown = b;
            if (_slot.Key == "gantry")
            {
                var g = await Task.Run(() => PresentationDrawing.OnGantry(px, Path.Combine(PresentationViewModel.KitDir, "gantry_view.bin.gz")));
                if (turn != _turn) return;
                shown = g.ToBitmap();
            }
            else if (_slot.Key == "sticker_wide") shown = PresentationDrawing.OnNumberPlate(b);
            else if (IsIcon) shown = PresentationDrawing.InLiveryList(b);
            (Shown, Flat, HasFile, Checks) = (shown, ReferenceEquals(shown, b) || IsIcon ? null : b, mine, checks);
            Raise(nameof(CanSwap));
            CanResize = mine && !checks[0].Ok && px.W >= _slot.W && Math.Abs((double)px.W / px.H * _slot.H / _slot.W - 1) < 0.02;
            NeedsLook = mine && checks.Any(c => c.Bad);
            IsReady = mine && !NeedsLook;
            Raise(nameof(CanValidate));
        }
        catch (Exception e)
        {
            if (turn != _turn) return;
            (HasFile, NeedsLook, IsReady) = (mine, mine, false);
            Raise(nameof(CanValidate));
            Checks = [new(false, L.F("This picture can't be read: {0}", e.Message))];
        }
    }

    List<PresentationCheck> Check(Pixels p)
    {
        var list = new List<PresentationCheck>();
        // the game's own plates aren't all of one size
        var right = p.W == _slot.W && p.H == _slot.H || IsPlate && (p.W, p.H) is (500, 223) or (486, 217) or (485, 218);
        list.Add(new(right, right ? L.F("Size: {0} x {1}", p.W, p.H) : L.F("Its size is {0} x {1}; the game's is {2} x {3}", p.W, p.H, _slot.W, _slot.H)));
        if (_slot.Transparent)
        {
            var clear = p.Data[3] < 10 && p.Data[(p.W - 1) * 4 + 3] < 10;
            list.Add(new(clear, clear ? L.T("Transparent around the plate") : L.T("The corners must be transparent")));
        }
        else
        {
            var full = true;
            for (var i = 3; i < p.Data.Length && full; i += 4) full = p.Data[i] == 255;
            list.Add(new(full, full ? L.T("No transparency, as it should be") : L.T("It must not have transparent parts")));
        }
        if (right && System.IO.File.Exists(Template(".png")))
        {
            using var t = new Bitmap(Template(".png"));
            var q = Pixels.Of(t);
            if ((q.W, q.H) == (p.W, p.H))
            {
                var other = 0;
                for (var i = 0; i < p.Data.Length; i += 4)
                    if (Math.Abs(p.Data[i] - q.Data[i]) + Math.Abs(p.Data[i + 1] - q.Data[i + 1]) + Math.Abs(p.Data[i + 2] - q.Data[i + 2]) > 24) other++;
                if (other < p.W * p.H / 200) list.Add(new(false, L.T("This is still the empty template")));
            }
        }
        return list;
    }
}

/// <summary>The round and the wide sticker, together.</summary>
public sealed class PresentationStickers : PresentationPart
{
    public IReadOnlyList<PresentationArt> Both { get; }

    public PresentationStickers(PresentationViewModel owner) : base(owner, L.T("Stickers"))
    {
        Both =
        [
            new(owner, L.T("Round sticker"), L.T("The rally's logo on the cars, on its own."), new("sticker_round", 800, 352, true)),
            new(owner, L.T("Wide sticker"), L.T("The band above the race number on the doors. The game draws the number and the white plate."), new("sticker_wide", 800, 240, false)),
        ];
        Count();
    }

    internal override void Look() { foreach (var b in Both) b.Look(); }
    internal void Count()
    {
        var sub = L.F("{0} of {1} pictures", Both.Count(b => b.IsReady), Both.Count);
        if (sub != Sub) Sub = sub;
        State(Both.All(b => b.IsReady), Both.Any(b => b.NeedsLook));
    }
}

/// <summary>An explanation that opens over the page: a picture, and texts with a heading each.</summary>
public sealed record PresentationGuide(string Title, IReadOnlyList<GuidePart> Parts, string? Image = null)
{
    public Bitmap? Picture { get; } = Image != null && File.Exists(Image) ? new Bitmap(Image) : null;
    public bool HasPicture => Picture != null;

    public static PresentationGuide Gantry() => new(L.T("Which part goes where"),
    [
        new("3", L.T("The sign. It lies on its side: turn your logo 90 degrees clockwise.")),
        new("1, 2", L.T("The two wide faces of the legs and their corners. They are mirrored on one leg: no text there.")),
        new("5, 6", L.T("The outer and the inner edge of the legs.")),
        new("4, 7, 8, 9", L.T("The beam: its top beside the sign, the sign's top edge, and its underside.")),
        new("10, 11, 12", L.T("The arm of the half gantry, which stands on one leg: underside, top and side.")),
        new("13, 14, 15", L.T("Cables and metal parts: leave them as they are.")),
        new("→", L.T("The green arrows point up on the real gantry.")),
    ], Path.Combine(PresentationViewModel.KitDir, "gantry_uv_guide.png"));

    public static PresentationGuide Data() => new(L.T("What these choices do in the game"),
    [
        new(L.T("Weather of"), L.T("The stage gets the weather of this rally of the game: which skies, rain or snow can come and how often, how warm it is and how much colder it gets higher up. Take the rally whose climate is closest.")),
        new(L.T("Tyre wear"), L.T("How hard the stage is on tyres. All the game's own stages are at Medium. The game's table sets the wear of the computer's drivers with it: 5 to 10 %, 10 to 15 % or 15 to 20 %. What it changes for your own tyres hasn't been measured.")),
        new(L.T("Tyres allowed"), L.T("The tyres offered before the start. Gravel: soft, medium and hard. Tarmac: soft, medium, hard and wet. Tarmac and snow: the same four, with winter and snow tyres. Snow: the snow tyre only. The launcher picks the set that fits the surface.")),
        new(L.T("Difficulty"), L.T("The level shown in the menu, from 1 to 10. A new location gets the average of its variants.")),
        new(L.T("Where they go"), L.T("They are written in the data sheet of the export, each with its field of the game's table (DT_TracksVariants), to fill in when you build the mod. The launcher doesn't change the game with them.")),
    ]);

    public static PresentationGuide Link() => new(L.T("How to get the road"),
    [
        new("Google Maps", L.T("Open Directions, click the start and the finish on the map, then drag the blue line onto the road you want. Copy the address of the page, or the link of the Share button.")),
        new("Mapy", L.T("Plan a route between the start and the finish, add points where it must pass, then copy the link of the Share button.")),
        new("Apple Maps, OpenStreetMap, Bing", L.T("Make the route and copy its link. The line between the points is found again, so check it on the map here.")),
        new(L.T("A file"), L.T("A GPX or KML file drawn or recorded along the road is the most exact: its line is used as it is.")),
        new(L.T("A stage you built"), L.T("Once your level drives, read it from the stage mod: length, heights, width and surface are then the real ones.")),
    ]);

    public static PresentationGuide Photos() => new(L.T("How to take the photos"),
    [
        new("1", L.T("Put the photo mod in the game with the button. It needs UE4SS, and the game must be closed.")),
        new("2", L.T("Drive the stage, stop where the view is good and open Photo Mode with the free camera.")),
        new("3", L.T("F5 goes to the next picture and shows its name and frame, F7 takes it at the right size.")),
        new("4", L.T("Come back here and press Take over my photos. Switch the mod off in UE4SS mods when you are done.")),
    ]);
}

public sealed record GuidePart(string Head, string Text);

/// <summary>A photo of the stage for the game's menu.</summary>
public sealed class PresentationPhoto(PresentationViewModel owner, string file, int w, int h, string title) : Observable
{
    DateTime? _seen = DateTime.MinValue;
    public string Name => file;
    public string Title => title;
    public string Size => $"{w} x {h}";
    public string Path => System.IO.Path.Combine(owner.Project!.Dir, "photos", file + ".png");
    public Bitmap? Picture { get; private set { var old = field; field = value; Raise(); PresentationDrawing.Drop(old, value); } }
    public bool IsReady { get; private set { field = value; Raise(); } }
    public string Note { get; private set { field = value; Raise(); } } = "";
    public ICommand Choose => new Command(() => _ = ChooseAsync());

    async Task ChooseAsync()
    {
        if (owner.PickPicture == null || await owner.PickPicture(L.F("Picture for: {0}", title)) is not { } f) return;
        owner.Try(() => Put(f));
        owner.LookAgain();
    }

    internal void Put(string from)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        owner.Keep(Path);
        using var b = new Bitmap(from);
        // a picture of another size is cut around its middle and shrunk; one too small is taken as it is, and said so
        if ((b.PixelSize.Width, b.PixelSize.Height) != (w, h) && b.PixelSize.Width >= w && b.PixelSize.Height >= h)
        {
            using var c = PresentationDrawing.Crop(b, w, h);
            c.Save(Path);
        }
        else b.Save(Path);
    }

    internal bool Look()
    {
        DateTime? time = File.Exists(Path) ? File.GetLastWriteTimeUtc(Path) : null;
        if (time == _seen) return false;
        _seen = time;
        _ = LoadAsync(time != null);
        return true;
    }

    async Task LoadAsync(bool there)
    {
        if (!there) { (Picture, IsReady, Note) = (null, false, L.T("To do")); owner.PhotosLooked(); return; }
        try
        {
            var (small, size) = await Task.Run(() =>
            {
                using var s = File.OpenRead(Path);
                using var b = new Bitmap(s);
                s.Position = 0;
                return (Bitmap.DecodeToWidth(s, Math.Min(360, b.PixelSize.Width)), b.PixelSize);
            });
            IsReady = size.Width == w && size.Height == h;
            Note = IsReady ? L.T("Ready") : L.F("Its size is {0} x {1}; the game's is {2} x {3}", size.Width, size.Height, w, h);
            Picture = small;
        }
        catch (Exception e) { (Picture, IsReady, Note) = (null, false, L.F("This picture can't be read: {0}", e.Message)); }
        owner.PhotosLooked();
    }
}

/// <summary>The menu photos, and the mod that takes them in Photo Mode.</summary>
public sealed class PresentationPhotos : PresentationPart
{
    public ObservableCollection<PresentationPhoto> Items { get; } = [];

    public ICommand OpenGuide => new Command(() => Owner.Guide = PresentationGuide.Photos());

    public PresentationPhotos(PresentationViewModel owner) : base(owner, L.T("Menu photos")) => Build();

    /// <summary>The list follows the variants.</summary>
    internal void Build()
    {
        var p = Owner.Project!;
        var want = p.Photos();
        if (Items.Select(i => (i.Name, i.Title)).SequenceEqual(want.Select((x, i) => (x.File, TitleOf(p, i))))) return;
        Items.Clear();
        for (var i = 0; i < want.Count; i++) Items.Add(new PresentationPhoto(Owner, want[i].File, want[i].W, want[i].H, TitleOf(p, i)));
        Look();
    }

    static string TitleOf(PresentationProject p, int i) => i < p.Variants.Count ? L.F("Banner: {0}", p.Variants[i].Name) : (i - p.Variants.Count) switch
    {
        0 => L.T("Background of the stage"),
        1 => L.T("Portrait of the location (only for a new one)"),
        _ => L.T("Loading screen"),
    };

    internal override void Look() { foreach (var i in Items) i.Look(); Count(); }

    internal void Count()
    {
        Sub = L.F("{0} of {1} pictures", Items.Count(i => i.IsReady), Items.Count);
        // the location's portrait is only needed for a new location
        IsReady = Items.Where((_, i) => i != Items.Count - 2).All(i => i.IsReady);
        NeedsLook = !IsReady && Items.Any(i => i.Picture != null);
    }

    static string ShotsDir => Path.Combine(GameInstall.SavedDir, "Screenshots", "Windows");

    public ICommand InstallMod => new Command(() => Owner.Try(() =>
    {
        if (Owner.Game() is not { } g) { Owner.Status = L.T("Game not found."); return; }
        if (Owner.GameRunning()) { Owner.Status = L.T("Close the game first."); return; }
        Ue4ssRuntime.Ensure(g); // the photo mod runs in UE4SS: put in when the game has none
        PresentationKit.InstallPhotoMod(g, Owner.Project!);
        Owner.ModsChanged();
        Owner.Status = L.T("The photo mod is on, with this stage's list of pictures. In the game: open Photo Mode with the free camera, F5 picks a picture, F7 takes it. Switch the mod off in UE4SS mods when you are done.");
    }));

    /// <summary>Takes the newest picture of each name from the game's screenshots.</summary>
    public ICommand Import => new Command(() => Owner.Try(() =>
    {
        var n = 0;
        foreach (var i in Items)
            if (PresentationKit.NewestShot(ShotsDir, i.Name) is { } f && (!File.Exists(i.Path) || File.GetLastWriteTimeUtc(f) > File.GetLastWriteTimeUtc(i.Path))) { i.Put(f); n++; }
        Owner.Status = n == 0 ? L.T("No new photo of this stage in the game's screenshots.") : L.N(n, "{0} photo taken over.", "{0} photos taken over.");
        Look();
    }));
}

/// <summary>A choice with a text of its own ("" = not chosen).</summary>
public sealed record ValueChoice(string Value, string Text)
{
    public override string ToString() => Text;
}

/// <summary>A landscape to tick, for the description.</summary>
public sealed class SceneChoice(string text, bool on, Action<bool> set) : Observable
{
    public string Text => text;
    public bool On { get; set { if (field == value) return; field = value; Raise(); set(value); } } = on;
}

public sealed record MeasuredRow(string Label, string Value);

/// <summary>A stage mod whose level can be read.</summary>
public sealed record StageModChoice(TableMods.LevelMod Mod, string Level, string Text)
{
    public override string ToString() => Text;
}

/// <summary>A way the stage is driven, as the page edits it.</summary>
public sealed class VariantItem(PresentationData owner, StageVariant v) : Observable
{
    public StageVariant Variant => v;
    public override string ToString() => v.Name;
    public string Title => v.Name.Length > 0 ? v.Name : "?";

    void Changed(params string[] more) { Raise(nameof(Title)); foreach (var m in more) Raise(m); owner.Changed(); }
    public string Name { get => v.Name; set { if (value == v.Name || value == null) return; v.Name = value; Changed(nameof(Name), nameof(NameCount)); } }
    public string StageName { get => v.StageName; set { if (value == v.StageName || value == null) return; v.StageName = value; Changed(nameof(StageName), nameof(StageNameCount)); } }
    public string NameCount => $"{v.Name.Length} / {PresentationProject.MaxName}";
    public string StageNameCount => $"{v.StageName.Length} / {PresentationProject.MaxStageName}";

    static string Km(double? d) => d?.ToString("0.###", CultureInfo.CurrentCulture) ?? "";
    internal static double? Number(string? s) => string.IsNullOrWhiteSpace(s) ? 0 :
        double.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d >= 0 ? d : null;
    /// <summary>Start and finish as driven, in km along the road ("" = the road's end on that side).</summary>
    public string Start { get => Km(v.Ends().Start); set => Type(true, value); }
    public string Finish { get => Km(v.Ends().Finish); set => Type(false, value); }
    public string StartHint => Hint(v.Reverse);
    public string FinishHint => Hint(!v.Reverse);
    string Hint(bool end) => (end ? owner.RoadKm(v) : 0).ToString("0.#", CultureInfo.CurrentCulture);

    void Type(bool start, string? text)
    {
        if (text == (start ? Start : Finish)) return;
        if (string.IsNullOrWhiteSpace(text)) SetEnd(start, null);
        else if (Number(text) is { } d) SetEnd(start, d);
        else EndsChanged();
    }

    internal void SetEnd(bool start, double? km)
    {
        v.SetEnd(start, km, owner.RoadKm(v));
        EndsChanged();
    }
    void EndsChanged() => Changed(nameof(Start), nameof(Finish), nameof(StartHint), nameof(FinishHint), nameof(Reverse));
    public bool Reverse { get => v.Reverse; set { if (value != v.Reverse) { v.Reverse = value; EndsChanged(); } } }

    // the targets beside the two boxes: the next click on the map sets that end
    public bool PinsStart { get; private set { field = value; Raise(); } }
    public bool PinsFinish { get; private set { field = value; Raise(); } }
    public ICommand PinStart => new Command(() => owner.Pin(this, PinsStart ? null : true));
    public ICommand PinFinish => new Command(() => owner.Pin(this, PinsFinish ? null : false));
    internal void Pinning(bool? start) => (PinsStart, PinsFinish) = (start == true, start == false);

    public static IReadOnlyList<int> SectorChoices { get; } = [1, 2, 3, 4, 5, 6, 7, 8, 9];
    public int Sectors { get => v.Sectors; set { if (value > 0 && value != v.Sectors) { v.Sectors = value; Changed(); } } }

    static List<ValueChoice> List(IEnumerable<string> values, Func<string, string> text) => [new("", L.T("Choose…")), .. values.Select(x => new ValueChoice(x, text(x)))];
    public IReadOnlyList<ValueChoice> Difficulties { get; } = List(Enumerable.Range(1, 10).Select(i => i.ToString(CultureInfo.InvariantCulture)), x => x);
    public IReadOnlyList<ValueChoice> Weathers { get; } = List(PresentationProject.WeatherNames, x => x == "MonteCarlo" ? "Monte Carlo" : x);
    public IReadOnlyList<ValueChoice> Wears { get; } = List(PresentationProject.WearLevels, x => L.T(x));
    public IReadOnlyList<ValueChoice> TyreSets { get; } = List(PresentationProject.TyreChoices, x => x switch
    {
        "GravelOnly" => L.T("Gravel"), "TarmacOnly" => L.T("Tarmac"), "TarmacSnow" => L.T("Tarmac and snow"), "FullSnow" => L.T("Snow"), _ => L.T("All"),
    });
    public ValueChoice? Difficulty { get => Difficulties.FirstOrDefault(c => c.Value == (v.Difficulty > 0 ? v.Difficulty.ToString(CultureInfo.InvariantCulture) : "")); set { if (value != null) { v.Difficulty = int.TryParse(value.Value, out var d) ? d : 0; Changed(); } } }
    public ValueChoice? Weather { get => Weathers.FirstOrDefault(c => c.Value == v.Weather); set { if (value != null) { v.Weather = value.Value; Changed(); } } }
    public ValueChoice? Wear { get => Wears.FirstOrDefault(c => c.Value == v.TyreWear); set { if (value != null) { v.TyreWear = value.Value; Changed(); } } }
    public ValueChoice? Tyres { get => TyreSets.FirstOrDefault(c => c.Value == v.Tyres); set { if (value != null) { v.Tyres = value.Value; Changed(); } } }
}

/// <summary>Stage data, map, elevation and description: one window, all from the same road.</summary>
public sealed class PresentationData : PresentationPart
{
    readonly MapServices _maps;
    PresentationProject P => Owner.Project!;
    CancellationTokenSource? _cts;
    MapRoad? _open;

    public PresentationData(PresentationViewModel owner, MapServices maps) : base(owner, L.T("Stage data, map and elevation"))
    {
        _maps = maps;
        _input = P.RoadInput;
        Fill();
    }

    // --- the road's source ---

    string _input;
    public string Input { get => _input; set { _input = value ?? ""; Raise(); Raise(nameof(IsRallyMaps)); } }
    public bool IsRallyMaps => MapLinks.IsRallyMaps(MapLinks.Clean(_input));
    public ICommand OpenRallyMaps => new Command(() => Shell.Open(MapLinks.Clean(_input)));
    public bool Busy { get; private set { field = value; Raise(); Raise(nameof(NotBusy)); } }
    public bool NotBusy => !Busy;
    public string ReadStatus { get; private set { field = value; Raise(); } } = "";
    public bool ReadFailed { get; private set { field = value; Raise(); } }
    public bool HasRoad => P.Roads.Count > 0;
    public bool NoRoad => !HasRoad;
    public bool ShowCredit => P.FromMap;
    public string Credit => MapServices.Credit;

    /// <summary>The roads a file draws, when there are several.</summary>
    public IReadOnlyList<string> Lines { get; private set { field = value; Raise(); Raise(nameof(HasLines)); } } = [];
    public bool HasLines => Lines.Count > 1;
    int _line;
    public int Line { get => _line; set { if (value < 0 || value == _line) return; _line = value; Raise(); if (_open != null && !Busy) _ = RunAsync(_ => Task.FromResult(_open)); } }

    public ICommand Read => new Command(() =>
    {
        if (Busy) return;
        var text = Input;
        Start(ct => RoadFinder.OpenAsync(_maps, text, ct), text);
    });
    public ICommand Stop => new Command(() => _cts?.Cancel());

    public ICommand OpenFile => new Command(() => _ = OpenFileAsync());
    async Task OpenFileAsync()
    {
        if (Busy || Owner.PickRoadFile == null || await Owner.PickRoadFile() is not { } f) return;
        Start(_ => Task.Run(() => MapLinks.ReadFile(f)), "");
    }

    string _newInput = "";
    void Start(Func<CancellationToken, Task<MapRoad>> open, string input)
    {
        (_open, _line, _newInput) = (null, 0, input);
        Lines = [];
        Raise(nameof(Line));
        _ = RunAsync(open);
    }

    async Task RunAsync(Func<CancellationToken, Task<MapRoad>> open)
    {
        (Busy, ReadFailed, ReadStatus) = (true, false, L.T("Reading the link…"));
        var project = P;
        using var cts = _cts = new CancellationTokenSource();
        try
        {
            var road = await open(cts.Token);
            if (road.IsDrawn && road.Lines.Count > 1 && Lines.Count == 0)
                Lines = road.Lines.Select((l, i) => $"{(l.Name.Length > 0 ? l.Name : L.F("Road {0}", i + 1))} · {StageRoadLine.FromGeo(l.Points).Along()[^1] / 1000:0.0} km").ToList();
            _open = road;
            Raise(nameof(Line));
            var notes = await RoadFinder.FillAsync(project, _maps, road, _line, s => Dispatcher.UIThread.Post(() => { if (Busy) ReadStatus = s; }), cts.Token);
            project.RoadInput = _newInput;
            project.Save();
            Done(project, notes);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { ReadStatus = L.T("Stopped: nothing was changed."); }
        catch (MapLinkException e) { Fail(e.Message); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { Fail(L.F("The map service can't be reached: {0}. Try again in a moment.", e.Message)); }
        catch (Exception e) { Fail(L.F("Error: {0}", e.Message)); }
        finally { _cts = null; Busy = false; }
    }

    void Fail(string why) => (ReadFailed, ReadStatus) = (true, why);

    void Done(PresentationProject project, List<string> notes)
    {
        if (Owner.Project != project) return; // another project was opened meanwhile: this one is saved
        ReadStatus = L.F("Road read from {0}.", project.RoadSource) + (notes.Count > 0 ? " " + L.F("To check: {0}.", string.Join("; ", notes)) : "");
        Fill();
        Owner.VariantsChanged();
    }

    // a stage mod
    public IReadOnlyList<StageModChoice> StageMods { get; private set { field = value; Raise(); } } = [];
    public StageModChoice? StageMod { get; set { field = value; Raise(); Raise(nameof(HasStageMod)); } }
    public bool HasStageMod => StageMod != null;
    public ICommand ListStageMods => new Command(() =>
    {
        if (Owner.Game() is not { } g) return;
        Owner.Try(() => StageMods = TableMods.FindLevels(g, Owner.Mods()).SelectMany(m => m.Levels.Select(l => new StageModChoice(m, l,
            TableMods.StageName(m.Mod.Id) + (m.Levels.Count > 1 ? " · " + l[(l.LastIndexOf('/') + 1)..] : "")))).ToList());
    });

    public ICommand ReadStageMod => new Command(() => _ = ReadModAsync());
    async Task ReadModAsync()
    {
        if (Busy || StageMod is not { } c || Owner.Game() is not { } g) return;
        if (ContentReader.ResolveUsmap(Owner.Settings.Usmap, g.BuildId) is not { } usmap) { Fail(L.T("The game's mappings or retoc are missing (Settings).")); return; }
        (Busy, ReadFailed, ReadStatus) = (true, false, L.F("Reading {0}…", c.Text));
        var project = P;
        using var cts = _cts = new CancellationTokenSource();
        try
        {
            var mine = c.Mod.Mod;
            var group = Owner.Mods().Where(m => m.Set.IsIoStore && !ModStore.IsLaunchers(m) && (m == mine || m.Folder.Length > 0 && m.Folder == mine.Folder)).ToList();
            var oodle = Owner.Settings.OodleDll;
            if (await Task.Run(() => StageRoads.Fill(project, g, usmap, oodle, c.Mod, c.Level, group, cts.Token)))
            {
                (_input, _open, Lines) = ("", null, []);
                Raise(nameof(Input));
                project.Save();
                // the mod's routes come first; after them, the variants of the author's that none of them is
                var left = project.Variants.Skip(project.Roads.Count).Select(v => v.Name).ToList();
                Done(project, left.Count == 0 ? [] : [L.F("not a route of the mod, but kept: {0} (look at the start and the finish)", string.Join(", ", left))]);
            }
            else Fail(L.T("No route the launcher can measure was found in this stage."));
        }
        catch (OperationCanceledException) { ReadStatus = L.T("Stopped: nothing was changed."); }
        catch (Exception e) { Fail(L.F("Error: {0}", e.Message)); }
        finally { _cts = null; Busy = false; }
    }

    internal void Leave() => _cts?.Cancel();

    // --- the variants ---

    public ObservableCollection<VariantItem> Variants { get; } = [];
    public VariantItem? Variant { get; set { if (value == null && Variants.Count > 0) return; EndPin(); field = value; Raise(); Raise(nameof(HasVariant)); Draw(); } }
    public bool HasVariant => Variant != null;
    public ICommand AddVariant => new Command(() =>
    {
        var v = new VariantItem(this, P.AddVariant(Variant?.Variant));
        Variants.Add(v);
        Variant = v;
        Changed();
        Owner.VariantsChanged();
    });
    public ICommand RemoveVariant => new Command(() =>
    {
        if (Variant is not { } v || Variants.Count < 2) return;
        P.Variants.Remove(v.Variant);
        var i = Variants.IndexOf(v);
        Variants.Remove(v);
        Variant = Variants[Math.Min(i, Variants.Count - 1)];
        Raise(nameof(Variant));
        Changed();
        Owner.VariantsChanged();
    });

    // --- start and finish on the map ---

    (VariantItem Item, bool Start)? _pin;
    public bool IsPinning => _pin != null;
    public string PinText => _pin is not { } p ? "" : p.Start ? L.T("Click on the map where it starts. Esc: leave it.") : L.T("Click on the map where it finishes. Esc: leave it.");
    public bool HasSpot { get; private set { field = value; Raise(); } }
    public double SpotX { get; private set { field = value; Raise(); } }
    public double SpotY { get; private set { field = value; Raise(); } }
    public double SpotTextX { get; private set { field = value; Raise(); } }
    public double SpotTextY { get; private set { field = value; Raise(); } }
    public string SpotText { get; private set { field = value; Raise(); } } = "";

    internal double RoadKm(StageVariant v) => v.Road >= 0 && v.Road < P.Roads.Count && P.Roads[v.Road].Count > 1 ? P.Roads[v.Road].Along()[^1] / 1000 : 0;

    internal void Pin(VariantItem v, bool? start)
    {
        _pin?.Item.Pinning(null);
        _pin = start is { } s ? (v, s) : null;
        v.Pinning(start);
        HasSpot = false;
        Raise(nameof(IsPinning)); Raise(nameof(PinText));
    }
    internal void EndPin() { if (_pin is { } p) Pin(p.Item, null); }

    double? Aim(double x, double y)
    {
        if (_pin is not { } p || p.Item.Variant.Road is var i && (i < 0 || i >= P.Roads.Count)) return null;
        var n = StageDrawing.Nearest(P.Roads[i], StageDrawing.Frame(P.Roads), x, y);
        (SpotX, SpotY, SpotText) = (n.X - 15, n.Y - 15, n.Km.ToString("0.00", CultureInfo.CurrentCulture) + " km");
        (SpotTextX, SpotTextY) = (n.X > StageDrawing.MapSize - 200 ? n.X - 190 : n.X + 26, Math.Clamp(n.Y - 26, 0, StageDrawing.MapSize - 52));
        HasSpot = true;
        return n.Km;
    }

    /// <summary>The pointer over the map (in its own 800 pixels); null: it left.</summary>
    internal void Hover((double X, double Y)? at) { if (at is { } a) Aim(a.X, a.Y); else HasSpot = false; }
    internal void Click(double x, double y)
    {
        if (_pin is not { } p || Aim(x, y) is not { } km) return;
        EndPin();
        p.Item.SetEnd(p.Start, Math.Round(km, 2));
    }

    public ICommand OpenDataGuide => new Command(() => Owner.Guide = PresentationGuide.Data());
    public ICommand OpenLinkGuide => new Command(() => Owner.Guide = PresentationGuide.Link());

    // --- the stage ---

    void Set(Action<PresentationProject> set) { set(P); Changed(); }
    public string FromPlace { get => P.From; set { if (value != P.From) Set(p => p.From = value ?? ""); } }
    public string ToPlace { get => P.To; set { if (value != P.To) Set(p => p.To = value ?? ""); } }
    public string Region { get => P.Region; set { if (value != P.Region) Set(p => p.Region = value ?? ""); } }
    public string Country { get => P.Country; set { if (value != P.Country) Set(p => p.Country = value ?? ""); } }
    public string Width
    {
        get => P.RoadWidth?.ToString("0.0#", CultureInfo.CurrentCulture) ?? "";
        set { if (VariantItem.Number(value) is { } d && (d == 0 ? null : (double?)d) != P.RoadWidth) Set(p => p.RoadWidth = d == 0 ? null : d); }
    }
    public string WidthHint => Variant != null && P.RoadWidth == null && P.WidthOf(Variant.Variant) is { } w ? (P.WidthIsGuess(Variant.Variant) ? "≈ " : "") + w.ToString("0.0", CultureInfo.CurrentCulture) : L.T("not known");
    public IReadOnlyList<ValueChoice> Surfaces { get; } =
        [new("", L.T("As read from the road")), new("Tarmac", L.T("Tarmac")), new("Gravel", L.T("Gravel")), new("Snow", L.T("Snow"))];
    public ValueChoice? Surface { get => Surfaces.First(s => s.Value == P.Surface); set { if (value != null && value.Value != P.Surface) Set(p => p.Surface = value.Value); } }

    // --- what comes out ---

    public Bitmap? Map { get; private set { var old = field; field = value; Raise(); PresentationDrawing.Drop(old, value); } }
    public Bitmap? Graph { get; private set { var old = field; field = value; Raise(); PresentationDrawing.Drop(old, value); } }
    public IReadOnlyList<MeasuredRow> Measured { get; private set { field = value; Raise(); } } = [];

    public string Description
    {
        get => P.Description;
        set { if (value == P.Description) return; P.Description = value ?? ""; Raise(nameof(DescriptionCount)); Raise(nameof(DescriptionOff)); Raise(); Owner.SaveSoon(); Count(); }
    }
    public string DescriptionCount => L.F("{0} characters (the game's own texts: {1} to {2})", P.Description.Length, PresentationProject.MinDescription, PresentationProject.MaxDescription);
    public bool DescriptionOff => P.Description.Length > PresentationProject.MaxDescription;
    int _draft;
    /// <summary>Another wording at each press.</summary>
    public ICommand Draft => new Command(() =>
    {
        for (var i = 0; i < 5; i++)
            if (P.Draft(_draft++) is { Length: > 0 } d && d != P.Description) { Description = d; return; }
    });
    public IReadOnlyList<SceneChoice> Scenes { get; private set { field = value; Raise(); } } = [];
    public ICommand CopyPrompt => new Command(() => Owner.Copy(P.Prompt()));
    public ICommand Paste => new Command(() => _ = PasteAsync());
    async Task PasteAsync() { if (Owner.Clip != null && await Owner.Clip() is { Length: > 0 } t) Description = t.Trim().Trim('"').ReplaceLineEndings(" "); }

    /// <summary>The project's values on screen again.</summary>
    void Fill()
    {
        var keep = Variant?.Variant.Id;
        Variants.Clear();
        foreach (var v in P.Variants)
        {
            RoadFinder.Usual(v, P.SurfacesOf(v).FirstOrDefault()?.Name);
            Variants.Add(new VariantItem(this, v));
        }
        Variant = Variants.FirstOrDefault(v => v.Variant.Id == keep) ?? Variants.FirstOrDefault();
        Scenes = StageText.Scenes.Select(s => new SceneChoice(L.T(s.Name), P.Landscape.Contains(s.Name), on =>
        {
            P.Landscape.Remove(s.Name);
            if (on) P.Landscape.Add(s.Name);
            Owner.SaveSoon();
        })).ToList();
        foreach (var n in new[] { nameof(HasRoad), nameof(NoRoad), nameof(ShowCredit), nameof(FromPlace), nameof(ToPlace), nameof(Region), nameof(Country), nameof(Width), nameof(Surface), nameof(HasVariant) }) Raise(n);
        Count();
    }

    internal void Changed() { Owner.SaveSoon(); Draw(); Count(); }

    void Count()
    {
        var full = P.Roads.Count > 0 && P.Description.Length > 0 && P.Variants.Count > 0 && P.Variants.All(v =>
            P.Route(v) != null && v.Difficulty > 0 && v.Weather != "" && v.TyreWear != "" && v.Tyres != "" && P.SurfacesOf(v).Count > 0);
        Sub = P.Roads.Count == 0 ? L.T("from a map link") : L.N(P.Variants.Count, "{0} variant", "{0} variants");
        IsReady = full && !DescriptionOff;
        NeedsLook = !IsReady && P.Roads.Count > 0;
    }

    /// <summary>What the two pictures on screen were drawn from, and the turn of the last drawing asked for.</summary>
    (List<StageRoadLine> Roads, int Road, double From, double To, bool Reverse)? _drawn;
    int _turn;

    void Draw()
    {
        Raise(nameof(WidthHint));
        var v = Variant?.Variant;
        var r = v == null ? null : P.Route(v);
        if (v == null || r == null) { _drawn = null; _turn++; (Map, Graph, Measured) = (null, null, v == null ? [] : [new(L.T("Length"), L.T("The start and the finish are at the same place"))]); return; }
        // a text typed elsewhere on the page leaves the pictures as they are
        var now = (P.Roads, v.Road, v.FromKm, v.ToKm, v.Reverse);
        if (_drawn != now) { _drawn = now; _ = DrawPicturesAsync(P, r); }
        static string M(double m) => m.ToString("0", CultureInfo.CurrentCulture) + " m";
        static string Km(double k) => k.ToString("0.0", CultureInfo.CurrentCulture);
        var rows = new List<MeasuredRow>
        {
            new(L.T("Length"), Km(r.LengthKm) + " km"),
            new(L.T("Sectors"), string.Join(" / ", r.SectorsKm.Select(Km)) + " km" + (r.SectorsMeasured ? "" : " · " + L.T("split evenly"))),
        };
        if (r.HasHeights) rows.AddRange([new(L.T("Lowest and highest point"), $"{M(r.Min)} / {M(r.Max)}"), new(L.T("Height at the start"), M(r.Z[0]))]);
        if (P.SurfacesOf(v) is { Count: > 0 } sf) rows.Add(new(L.T("Surface"), string.Join(", ", sf.Select(s => $"{L.T(s.Name)} {s.Share * 100:0} %"))));
        if (r.Start is { } g) rows.Add(new(L.T("Start on the globe"), FormattableString.Invariant($"{g.Lat:0.00000}, {g.Lon:0.00000}")));
        if (P.RoadNames.Count > 0) rows.Add(new(L.T("Roads"), string.Join(", ", P.RoadNames)));
        Measured = rows;
    }

    async Task DrawPicturesAsync(PresentationProject p, VariantRoute r)
    {
        var turn = ++_turn;
        if (Map != null) await Task.Delay(150); // until the typing stops
        if (turn != _turn || Owner.Project != p) return;
        Owner.Try(() =>
        {
            Map = PresentationDrawing.VariantMap(p, r);
            Graph = r.HasHeights ? PresentationDrawing.Graph(r) : null;
        });
    }

    internal override void Look() { }
}

/// <summary>Mod presentation (experimental): everything that makes a mod look finished in the game's menus, made here and
/// exported for Unreal: a stage's gantry, plate, stickers, data, map, elevation, description and photos; a car's livery icon.</summary>
public sealed class PresentationViewModel : Observable
{
    readonly DispatcherTimer _look = new() { Interval = TimeSpan.FromSeconds(1.5) }, _save = new() { Interval = TimeSpan.FromMilliseconds(700) };
    readonly MapServices _maps;
    readonly string _root;

    public PresentationViewModel(Func<GameInstall?> game, Func<bool> gameRunning, Func<IReadOnlyList<PakMod>> mods, LauncherSettings settings, Action modsChanged, string? root = null, MapServices? maps = null)
    {
        (Game, GameRunning, Mods, Settings, ModsChanged) = (game, gameRunning, mods, settings, modsChanged);
        _root = root ?? PresentationProject.DefaultRoot;
        _maps = maps ?? new MapServices(PresentationKit.ServerList());
        _look.Tick += (_, _) => { foreach (var p in Parts) p.Look(); };
        _save.Tick += (_, _) => SaveNow();
    }

    internal Func<GameInstall?> Game { get; }
    internal Func<bool> GameRunning { get; }
    internal Func<IReadOnlyList<PakMod>> Mods { get; }
    internal LauncherSettings Settings { get; }
    internal Action ModsChanged { get; }
    // the window's part: file boxes and the clipboard
    public Func<string, Task<string?>>? PickPicture { get; set; }
    public Func<Task<string?>>? PickRoadFile { get; set; }
    public Func<string, Task>? SetClip { get; set; }
    public Func<Task<string?>>? Clip { get; set; }

    /// <summary>The templates, next to the launcher (or in the repository, for a debug build).</summary>
    public static string KitDir { get; } = PresentationKit.FindKit();

    public string Status { get; set { field = value; Raise(); } } = "";

    /// <summary>The explanation open over the page.</summary>
    public PresentationGuide? Guide { get; set { field = value; Raise(); Raise(nameof(HasGuide)); } }
    public bool HasGuide => Guide != null;
    public ICommand CloseGuide => new Command(() => Guide = null);
    /// <summary>Esc: closes the explanation, or leaves the map alone.</summary>
    internal bool Escape()
    {
        if (!Active) return false;
        if (Guide != null) { Guide = null; return true; }
        if (Data is not { IsPinning: true } d) return false;
        d.EndPin();
        return true;
    }

    /// <summary>The page is on screen: files saved from other programs are looked for.</summary>
    public bool Active
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (value) { Reload(); _look.Start(); } else { _look.Stop(); SaveNow(); }
        }
    }

    // --- projects ---

    public bool IsCar { get; set { if (field == value) return; field = value; Raise(); Raise(nameof(IsStage)); Reload(); } }
    public bool IsStage { get => !IsCar; set { if (value) IsCar = false; else Raise(); } }
    public ObservableCollection<PresentationChoice> Projects { get; } = [];
    public PresentationChoice? Choice { get; set { if (field == value) return; field = value; Raise(); if (value != null) Open(value.Project); } }
    public PresentationProject? Project { get; private set { field = value; Raise(); Raise(nameof(HasProject)); Raise(nameof(NoProject)); } }
    public bool HasProject => Project != null;
    public bool NoProject => !HasProject;

    public string NewName { get; set { field = value; Raise(); } } = "";
    public ICommand Create => new Command(() => Try(() =>
    {
        if (string.IsNullOrWhiteSpace(NewName)) { Status = L.T("Give it a name first."); return; }
        var p = PresentationProject.Create(_root, NewName, IsCar);
        NewName = "";
        Reload(p.Dir);
        Status = "";
    }));

    /// <summary>Reads the projects again; the open one stays open.</summary>
    void Reload(string? dir = null)
    {
        SaveNow();
        dir ??= Project?.Dir;
        List<PresentationProject> all;
        try { all = PresentationProject.All(_root).Where(p => p.IsCar == IsCar).ToList(); } catch (Exception e) { Status = L.F("Error: {0}", e.Message); all = []; }
        var open = Project is { } o && all.Any(p => p.Dir == o.Dir) && dir == o.Dir ? o : null;
        Projects.Clear();
        foreach (var p in all) Projects.Add(new PresentationChoice(open != null && p.Dir == open.Dir ? open : p));
        Choice = null;
        Choice = Projects.FirstOrDefault(p => p.Project.Dir == dir) ?? Projects.FirstOrDefault();
        if (Choice == null) Open(null);
    }

    void Open(PresentationProject? p)
    {
        if (p != null && ReferenceEquals(p, Project)) return;
        SaveNow();
        foreach (var d in Parts.OfType<PresentationData>()) d.Leave();
        Part = null;
        Parts.Clear();
        Project = p;
        if (p == null) { CountReady(); return; }
        if (p.IsCar)
            Parts.Add(new PresentationArt(this, L.T("Livery icon"), L.T("The small square next to the livery's name: the car's main colour and the one thing people know the livery by. No car, no text."), new("livery_icon", 48, 48, false)));
        else
        {
            Parts.Add(new PresentationData(this, _maps));
            Parts.Add(new PresentationArt(this, L.T("Rally plate"), L.T("The rally's logo in the menu. Only needed for a new location: a stage added to one of the game's rallies uses that rally's."), new("plate", 483, 219, true)));
            Parts.Add(new PresentationArt(this, L.T("Gantry"), L.T("The start and finish arch. Its sign lies on its side in the texture: turn your logo 90 degrees clockwise. Parts 1 and 2 are mirrored on one leg: no text there."), new("gantry", 2048, 2048, false)));
            Parts.Add(new PresentationStickers(this));
            Parts.Add(new PresentationPhotos(this));
        }
        foreach (var x in Parts) x.Look();
        Part = Parts[0];
        CountReady();
    }

    // --- parts ---

    public ObservableCollection<PresentationPart> Parts { get; } = [];
    public PresentationPart? Part
    {
        get;
        set
        {
            field = value;
            foreach (var p in Parts) p.IsPicked = p == value;
            (value as PresentationArt)?.Maker?.Look();
            foreach (var d in Parts.OfType<PresentationData>()) d.EndPin();
            Raise(); Raise(nameof(Arts)); Raise(nameof(Data)); Raise(nameof(Photos)); Raise(nameof(IsArt)); Raise(nameof(IsData)); Raise(nameof(IsPhotos));
        }
    }
    /// <summary>The pictures of the part on screen: one, or the two stickers.</summary>
    public IReadOnlyList<PresentationArt> Arts => Part switch { PresentationArt a => [a], PresentationStickers s => s.Both, _ => [] };
    public PresentationData? Data => Part as PresentationData;
    public PresentationPhotos? Photos => Part as PresentationPhotos;
    public bool IsArt => Arts.Count > 0;
    public bool IsData => Data != null;
    public bool IsPhotos => Photos != null;
    public string ReadyText => Parts.Count == 0 ? "" : L.F("{0} of {1} ready", Parts.Count(p => p.IsReady), Parts.Count);
    public double ReadyShare => Parts.Count == 0 ? 0 : 100.0 * Parts.Count(p => p.IsReady) / Parts.Count;
    internal void CountReady() { foreach (var s in Parts.OfType<PresentationStickers>()) s.Count(); Raise(nameof(ReadyText)); Raise(nameof(ReadyShare)); }
    internal void LookAgain() { foreach (var p in Parts) p.Look(); }
    internal void PhotosLooked() { foreach (var p in Parts.OfType<PresentationPhotos>()) p.Count(); }
    internal void VariantsChanged() { foreach (var p in Parts.OfType<PresentationPhotos>()) p.Build(); }

    // --- shared by the parts ---

    internal void SaveSoon() { _save.Stop(); _save.Start(); }
    void SaveNow()
    {
        if (!_save.IsEnabled) return;
        _save.Stop();
        if (Project is { } p) Try(p.Save);
        VariantsChanged(); // a renamed variant
    }

    internal void Try(Action a) { try { a(); } catch (Exception e) { Status = L.F("Error: {0}", e.Message); } }

    /// <summary>The gantry and the stickers, from the validated plate. Those the author made or changed are left alone.</summary>
    internal async Task MakeAll()
    {
        var p = Project;
        List<string> made = [], own = [];
        Status = L.T("Making the gantry and the stickers…");
        foreach (var a in Parts.OfType<PresentationArt>().Where(a => a.IsGantry).Concat(Parts.OfType<PresentationStickers>().SelectMany(s => s.Both)).ToList())
        {
            if (Project != p) return;
            if (File.Exists(a.File) && !a.IsMade) { own.Add(a.Title); continue; }
            if (!await a.MakeAgain()) return; // it said why
            made.Add(a.Title);
        }
        if (Project != p) return;
        var text = made.Count == 0 ? "" : L.F("Plate validated. Made from it: {0}.", string.Join(", ", made));
        if (own.Count > 0) text += (text == "" ? "" : " ") + L.F("Your own pictures were kept: {0}. To replace one, press Make it from the plate there.", string.Join(", ", own));
        Status = text;
    }

    internal void Copy(string text)
    {
        if (SetClip == null) return;
        _ = SetClip(text);
        Status = L.T("Copied. Paste it into your AI assistant and fill in the parts in [brackets].");
    }

    /// <summary>A picture about to be replaced is kept beside it, once (name.before.png).</summary>
    internal void Keep(string file)
    {
        if (File.Exists(file)) File.Copy(file, Path.ChangeExtension(file, ".before.png"), overwrite: true);
    }

    public ICommand OpenFolder => new Command(() => { if (Project is { } p) Shell.Open(p.Dir); });

    /// <summary>All that is made so far, under the names the game's rows use, with the data sheet.</summary>
    public ICommand Export => new Command(() => Try(() =>
    {
        if (Project is not { } p) return;
        SaveNow();
        var dir = Path.Combine(p.Dir, "export");
        var n = ExportTo(p, dir);
        Status = L.N(n, "{0} picture exported, to import in Unreal.", "{0} pictures exported, to import in Unreal.");
        Shell.Open(dir);
    }));

    /// <returns>how many pictures were written.</returns>
    static int ExportTo(PresentationProject p, string dir)
    {
        Directory.CreateDirectory(dir);
        var n = 0;
        void Put(Bitmap b, string name) { using (b) b.Save(Path.Combine(dir, name + ".png")); n++; }
        void Copy(string from, string name) { if (File.Exists(from)) { File.Copy(from, Path.Combine(dir, name + ".png"), true); n++; } }
        string At(string f) => Path.Combine(p.Dir, f + ".png");
        if (p.IsCar) Copy(At("livery_icon"), "icon");
        else
        {
            Copy(At("gantry"), $"T_{p.Stem}_Gantry");
            Copy(At("plate"), $"T_{p.Stem}_Plate");
            Copy(At("sticker_round"), $"T_{p.Stem}_StickerRound");
            Copy(At("sticker_wide"), $"T_{p.Stem}_StickerWide");
            if (p.Roads.Count > 0) Put(PresentationDrawing.BaseMap(p), $"T_{p.Stem}_Map");
            foreach (var v in p.Variants)
            {
                if (p.Route(v) is not { } r) continue;
                Put(PresentationDrawing.VariantMap(p, r), $"T_{p.Stem}_{v.Id}_Map");
                if (r.HasHeights) Put(PresentationDrawing.Graph(r), $"T_{p.Stem}_{v.Id}_Elevation");
            }
            foreach (var (file, _, _, _) in p.Photos()) Copy(Path.Combine(p.Dir, "photos", file + ".png"), file);
            foreach (var v in p.Variants)
                if (Path.Combine(p.Dir, "photos", $"T_{p.Stem}_{v.Id}.png") is var banner && File.Exists(banner))
                {
                    using var b = new Bitmap(banner);
                    Put(PresentationDrawing.Crop(b, 170, 100), $"T_{p.Stem}_{v.Id}_Lobby");
                }
            File.WriteAllText(Path.Combine(dir, "data_sheet.md"), p.DataSheet());
        }
        return n;
    }
}
