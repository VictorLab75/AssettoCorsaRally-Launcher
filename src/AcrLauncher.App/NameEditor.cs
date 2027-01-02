using System.Windows.Input;
using AcrLauncher.Content;
using AcrLauncher.Core;

namespace AcrLauncher.App;

/// <summary>One name in the edit box: what is typed, and the game's own.</summary>
public sealed class NameField : Observable
{
    public required string Label { get; init; }
    /// <summary>False for the next ones of a list (a car's liveries): under the first one's label.</summary>
    public bool HasHeader => Label != "" || IsChanged;
    /// <summary>The game's (or the mod's) name; an empty box goes back to it.</summary>
    public required string Game { get; init; }
    public string GameText => Game == "" ? "" : L.F("In the game: {0}", Game);
    public string Text { get; set { field = value ?? ""; Raise(); Raise(nameof(IsChanged)); Raise(nameof(HasHeader)); } } = "";
    public bool IsChanged => Game != "" && Text.Trim() != Game;
    /// <summary>Names already in use, offered while typing.</summary>
    public IReadOnlyList<string> Suggestions { get; init; } = [];
    /// <summary>A brand or class: "Change it for every Rally2 car" (empty: no such choice).</summary>
    public string AllText { get; init; } = "";
    public bool HasAll => AllText != "";
    public bool All { get; set { field = value; Raise(); } }
    /// <summary>What else the name changes ("For every stage of this rally").</summary>
    public string Note { get; init; } = "";
    public bool HasNote => Note != "";
    public ICommand UseGame => new Command(() => Text = Game);
    /// <summary>Writes the field into the settings' names.</summary>
    public required Action<NameField, IDictionary<string, string>> Keep { get; init; }
}

/// <summary>A picture in the edit box: the picked livery's, the car's own, or the main stage's. Changes apply at once (Save is for the names).</summary>
public sealed class PictureField : Observable
{
    /// <summary>"Picture for the livery …", "Picture for the car" or "Picture for the stage and all its variants".</summary>
    public required string For { get; init; }
    /// <summary>The "Choose picture" button's tooltip.</summary>
    public required string Tip { get; init; }
    /// <summary>Why a picked file wasn't taken (a render's problems are the <see cref="Studio"/>'s).</summary>
    public string Error { get; set { field = value; Raise(); Raise(nameof(HasError)); } } = "";
    public bool HasError => Error != "";
    public required string PickTitle { get; init; }
    public required ContentCard Card { get; init; }
    public bool HasOwn { get; set { field = value; Raise(); } }
    /// <summary>Stores a picture file for the car or livery; null goes back to the game's or the mod's.</summary>
    public required Func<string?, Task> Set { get; init; }
    public ICommand Reset => new Command(() => _ = Set(null));
    /// <summary>The Car Studio renders, or null (stages).</summary>
    public PictureRender? Studio { get; init; }
    public bool CanRender => Studio != null;
    public Action StartRender { get; init; } = () => { };
    public ICommand Render => new Command(StartRender);
}

/// <summary>Car pictures made on this PC by Car Studio (an optional download): one at a time; a render goes on when the
/// box it was started from is closed.</summary>
public sealed class PictureRender(Func<ContentCard, LiveryEntry?, Action<double>, CancellationToken, Task<string?>> run, CarStudioViewModel carStudio, LauncherSettings settings) : Observable
{
    /// <summary>The car wears its night lamps on the pictures made (kept for the next ones).</summary>
    public bool NightPods
    {
        get => settings.NightPodsOnPictures;
        set { if (value == settings.NightPodsOnPictures) return; settings.NightPodsOnPictures = value; try { settings.Save(); } catch { } Raise(); }
    }
    /// <summary>Whether Car Studio is there: the render buttons are grey without it, and a click offers the download.</summary>
    public CarStudioViewModel CarStudio => carStudio;
    /// <summary>True when a render can start; else the download is offered, or one is running already.</summary>
    public bool CanStart()
    {
        if (Running) return false;
        if (carStudio.Installed) return true;
        carStudio.Ask();
        return false;
    }

    CancellationTokenSource? _cts;
    public bool Running { get; private set { field = value; Raise(); Raise(nameof(Idle)); } }
    public bool Idle => !Running;
    public double Percent { get; private set { field = value; Raise(); Raise(nameof(Text)); } }
    public string Text => L.F("Rendering the picture… {0} %", (int)Percent);
    public string Error { get; set { field = value; Raise(); Raise(nameof(HasError)); } } = "";
    public bool HasError => Error != "";
    public ICommand Stop => new Command(() => _cts?.Cancel());

    /// <summary>Renders a car in a livery (null: its standard one); the picture file, or null when stopped or failed
    /// (then <see cref="Error"/> says why).</summary>
    public async Task<string?> RunAsync(ContentCard card, LiveryEntry? livery)
    {
        if (Running) return null;
        Error = ""; Percent = 0; Running = true;
        using var cts = _cts = new CancellationTokenSource();
        try
        {
            return await run(card, livery, f => Avalonia.Threading.Dispatcher.UIThread.Post(() => Percent = f * 100), cts.Token);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception) when (cts.IsCancellationRequested) { return null; }
        catch (Exception ex) { Error = L.F("The picture could not be rendered: {0}", ex.Message); return null; }
        finally { _cts = null; Running = false; }
    }
}

/// <summary>The box behind a livery's picture button: the livery's icon (left) and the picture of the car wearing it (right).
/// Launcher only; changes apply at once.</summary>
public sealed class LiveryPictures : Observable
{
    public required ContentCard Card { get; init; }
    public required string Livery { get; init; }
    public Avalonia.Media.Imaging.Bitmap? Icon { get; set { field = value; Raise(); Raise(nameof(NoIcon)); } }
    public bool NoIcon => Icon == null;
    public Avalonia.Media.Imaging.Bitmap? Picture { get; set { field = value; Raise(); Raise(nameof(NoPicture)); } }
    public bool NoPicture => Picture == null;
    public bool HasOwnIcon { get; set { field = value; Raise(); } }
    public bool HasOwnPicture { get; set { field = value; Raise(); } }
    public string Error { get; set { field = value; Raise(); Raise(nameof(HasError)); } } = "";
    public bool HasError => Error != "";
    public PictureRender? Studio { get; init; }
    /// <summary>Stores a file as the icon or the picture; null goes back to the game's or the mod's.</summary>
    public required Func<string?, Task> SetIcon { get; init; }
    public required Func<string?, Task> SetPicture { get; init; }
    public required Action StartRender { get; init; }
    public required Action Closed { get; init; }
    public ICommand ResetIcon => new Command(() => _ = SetIcon(null));
    public ICommand ResetPicture => new Command(() => _ = SetPicture(null));
    public ICommand Render => new Command(StartRender);
    public ICommand Close => new Command(Closed);
}

/// <summary>How the favorite cars or stages are shown: as any other, first, or alone.</summary>
public sealed class FavoriteView : Observable
{
    readonly string _none;
    readonly Func<IEnumerable<ContentCard>> _cards;
    string _mode;

    /// <param name="mode">"First", "Only" or null</param>
    public FavoriteView(string all, string none, Func<IEnumerable<ContentCard>> cards, string? mode, Action<string?> set)
    {
        _none = none;
        _cards = cards;
        _mode = mode is "First" or "Only" ? mode : "";
        ChoiceItem Choice(string label, string m) => new(label, () => _mode == m, () => { _mode = m; set(m == "" ? null : m); });
        Choices = [Choice(all, ""), Choice(L.T("Favorites first"), "First"), Choice(L.T("Favorites only"), "Only")];
    }

    public IReadOnlyList<ChoiceItem> Choices { get; }
    public bool First => _mode == "First";
    public bool Only => _mode == "Only";
    public bool Used => _mode != "";
    public string Tip => Used ? Choices.First(c => c.IsOn).Label : L.T("Favorites");
    /// <summary>Favorites only, and there are none: how to add one.</summary>
    public string EmptyText => Only && _cards().Any() && !_cards().Any(c => c.IsFavorite && c.Source.Enabled) ? _none : "";

    internal void Refresh()
    {
        foreach (var c in Choices) c.RaiseOn();
        foreach (var p in new[] { nameof(First), nameof(Only), nameof(Used), nameof(Tip), nameof(EmptyText) }) Raise(p);
    }
}

/// <summary>One line of a small drop-down list (how cars are sorted, which are shown).</summary>
public sealed class ChoiceItem(string label, Func<bool> isOn, Action pick) : Observable
{
    public string Label => label;
    public bool IsOn => isOn();
    public ICommand Pick => new Command(pick);
    internal void RaiseOn() => Raise(nameof(IsOn));
}

/// <summary>The box that edits a car's or a stage's names and its picture, over the window.</summary>
public sealed class NameEditor(string title, IReadOnlyList<NameField> fields, Action<NameEditor> save, Action close, PictureField? picture = null) : Observable
{
    public PictureField? Picture => picture;
    public bool HasPicture => picture != null;
    public string Title => title;
    public IReadOnlyList<NameField> Fields => fields;
    public ICommand Save => new Command(() => save(this));
    public ICommand Close => new Command(close);
}
