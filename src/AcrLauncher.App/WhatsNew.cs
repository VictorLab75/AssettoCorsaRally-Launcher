using System.Text.RegularExpressions;
using System.Windows.Input;
using AcrLauncher.Core;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace AcrLauncher.App;

/// <summary>One line of the notes: what changed, and a few words more in grey.</summary>
public sealed record ReleaseNote(string Text, string Detail = "")
{
    public string DetailText => Detail == "" ? "" : " " + Detail;
}

/// <summary>A piece of a line of credits: plain words, or a name that opens its page.</summary>
public sealed record CreditPart(string Text, string Url = "")
{
    public bool IsLink => Url != "";
    public ICommand Open => new Command(() => Shell.Open(Url));

    /// <summary>"By {0} and {1}" with the names in their places, so that each language keeps its own order and words.</summary>
    public static IReadOnlyList<CreditPart> Split(string text, params CreditPart[] names) =>
        Regex.Split(text, @"(\{\d\})").Where(t => t != "").Select(t => t[0] == '{' ? names[t[1] - '0'] : new CreditPart(t)).ToList();
}

/// <summary>
/// The window that says what an update brought: once, the first time the updated launcher starts, and again from
/// Settings. A later release needs its own notes here, with <see cref="Release"/>, or <see cref="Has"/> false. The box at
/// its top is in Pages/WhatsNewView.axaml.
/// </summary>
public sealed class WhatsNewViewModel(LauncherSettings settings, Action showCars) : Observable
{
    /// <summary>The release the window is about: a player who saw it for this one doesn't get it again.</summary>
    public const string Release = "0.1.25";

    /// <summary>This release has such a window.</summary>
    public static bool Has => true;
    public string Title => "ACR Launcher " + Release + " Hotfix";
    public bool IsOpen { get; private set { field = value; Raise(); } }

    // --- the box at the top: a new car, made and published by others ---
    public string CarText => L.T("The wait is over: the car that dominated the World Rally Championship from 2022 to 2026 is here. 1.6-litre turbo, over 370 PS, four-wheel drive, 1,180 kg.");
    public string CarLiveries => L.T("Three liveries included: TGR 2026, TGR 2025 and Ogier 2026. Launch control and automatic anti-lag work in offline Free Practice.");
    public string CarThanks => L.T("Thanks to Quentin Vialatte and Gostair for the test driving.");
    /// <summary>Its makers, each name a link to their Patreon.</summary>
    public IReadOnlyList<CreditPart> CarCredits { get; } = CreditPart.Split(L.T("By {0}, {1} and {2}"),
        new("ViK", "https://www.patreon.com/cw/Viko00"),
        new("LF Simracing", "https://www.patreon.com/cw/LFSimRacingMods"),
        new(L.T("Victor from ACRLauncher"), "https://www.patreon.com/c/ACRLauncher"));
    /// <summary>Its picture; none in a build without the file.</summary>
    public Bitmap? CarPicture => field ??= Picture("yaris-rally1.jpg");
    public bool HasCarPicture => CarPicture != null;

    static Bitmap? Picture(string file)
    {
        var uri = new Uri("avares://AcrLauncher/Assets/WhatsNew/" + file);
        if (!AssetLoader.Exists(uri)) return null;
        using var s = AssetLoader.Open(uri);
        return Bitmap.DecodeToWidth(s, 1160);
    }

    /// <summary>To the Mod library's Cars tab, where the car is.</summary>
    public ICommand CarCommand => new Command(() => { Close(); showCars(); });

    public IReadOnlyList<ReleaseNote> Added { get; } =
    [
        new(L.T("Delete UE4SS mods from the launcher"), L.T("like your other mods")),
        new(L.T("Wheel buttons in a UE4SS mod's Keys panel"), L.T("for mods that support it, on Windows")),
        new(L.T("Safer updates"), L.T("one that stops halfway leaves your version whole")),
        new(L.T("Broken download links are named as such")),
    ];
    public IReadOnlyList<ReleaseNote> Fixed { get; } =
    [
        new(L.T("One broken mod stopped the whole merge"), L.T("it is now left out and named")),
        new(L.T("Game crash in Time Attack and Free Practice"), L.T("when a deleted car was still selected in the save")),
        new(L.T("Deleted Mod library liveries came back")),
        new(L.T("Mods marked red because of another mod's old menu entries")),
        new(L.T("The same mod check closed the launcher at every start")),
        new(L.T("Linux: \"Not enough room\" with plenty of room")),
    ];

    public void ShowOnce() { if (Has && settings.WhatsNewSeen != Release) IsOpen = true; }

    public ICommand OpenCommand => new Command(() => IsOpen = true);
    public ICommand CloseCommand => new Command(Close);

    void Close()
    {
        IsOpen = false;
        MarkSeen();
    }

    /// <summary>Counts as seen once it is on screen, so that closing the whole launcher over it doesn't bring it back.</summary>
    public void MarkSeen()
    {
        if (settings.WhatsNewSeen == Release) return;
        settings.WhatsNewSeen = Release;
        try { settings.Save(); } catch { }
    }

    public ICommand AllChangesCommand => new Command(() => Shell.Open(UpdateCheck.ReleasesPage));
}
