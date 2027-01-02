using System.Windows.Input;
using AcrLauncher.Core;

namespace AcrLauncher.App;

/// <summary>One of the launcher's own add-ons for the game, with its switch and its keys.</summary>
public sealed class ExtraItem(ExtrasViewModel owner, string title, string text, Func<bool> get, Action<bool> set, string keyPrefix) : Observable
{
    public string Title => title;
    public string Text => text;
    public bool IsOn { get => get(); set { if (value == get()) return; set(value); owner.Changed(); } }
    /// <summary>Why it doesn't run though it is on.</summary>
    public string Note { get; set { field = value; Raise(); Raise(nameof(HasNote)); Raise(nameof(ShowKeys)); } } = "";
    public bool HasNote => Note != "";
    public IReadOnlyList<KeyRowItem> Keys { get; private set { field = value; Raise(); Raise(nameof(ShowKeys)); } } = [];
    public bool ShowKeys => IsOn && !HasNote && Keys.Count > 0;

    internal void Update(Ue4ssKeysViewModel? keys)
    {
        Keys = keyPrefix == "" || keys == null ? [] : keys.Rows.Where(r => r.Action.Id.StartsWith(keyPrefix, StringComparison.Ordinal)).ToList();
        Raise(nameof(IsOn)); Raise(nameof(ShowKeys));
    }
}

/// <summary>Settings, Extras: small add-ons for the game that come with the launcher (<see cref="Extras"/>).</summary>
public sealed class ExtrasViewModel : Observable
{
    readonly Func<GameInstall?> _game;
    readonly LauncherSettings _settings;
    readonly Func<IEnumerable<ModKeys>> _otherKeys;
    readonly Func<KeyCombo?> _restart;
    readonly ExtraItem _freeCam;
    readonly Func<IReadOnlyList<Extras.CarPicture>?> _pictures;

    /// <param name="otherKeys">the keys of the player's UE4SS mods that are on</param>
    /// <param name="restart">the restart key, when one is set</param>
    /// <param name="pictures">the livery pictures for car select; null while the cars are being read</param>
    public ExtrasViewModel(Func<GameInstall?> game, LauncherSettings settings, Func<IEnumerable<ModKeys>> otherKeys, Func<KeyCombo?> restart, RestartButtonViewModel restartButton,
        Func<IReadOnlyList<Extras.CarPicture>?> pictures)
    {
        (_game, _settings, _otherKeys, _restart, RestartButton, _pictures) = (game, settings, otherKeys, restart, restartButton, pictures);
        _freeCam = new(this, L.T("Free camera"), L.T("In Photo Mode, the free camera flies anywhere on the stage, as fast as you want."),
            () => settings.ExtraFreeCamera, v => settings.ExtraFreeCamera = v, "camera_");
        Items =
        [
            new(this, L.T("Skip the title screens"), L.T("The logos and \"press any key\" are passed by themselves: the game goes straight to its main menu."),
                () => settings.ExtraSkipTitles, v => settings.ExtraSkipTitles = v, ""),
            _freeCam,
            new(this, L.T("Livery pictures in the game's menus"), L.T("Car select and the race setup screen show each car in the livery you picked for it, with the livery pictures you made or chose on the Cars page (a livery's picture button). A livery without a picture shows the car's."),
                () => settings.ExtraCarPictures, v => settings.ExtraCarPictures = v, ""),
        ];
    }

    public IReadOnlyList<ExtraItem> Items { get; }
    /// <summary>The wheel button that restarts the stage (its keyboard key is on the Rally page).</summary>
    public RestartButtonViewModel RestartButton { get; }
    public bool HasUe4ss => _game() is { } g && Ue4ssMods.Installed(g);
    public bool NoUe4ss => !HasUe4ss;
    public string Status { get; private set { field = value; Raise(); } } = "";
    /// <summary>The keys panel behind the rows (a key being picked).</summary>
    public Ue4ssKeysViewModel? Keys { get; private set; }

    public void Changed()
    {
        try { _settings.Save(); } catch { }
        Reload();
        if (Status == "") Status = L.T("Used from the next game start.");
    }

    static string KeyText(string id) => id switch
    {
        "camera_mode" => L.T("Through everything, fly anywhere, or the game's own camera"),
        "camera_faster" => L.T("Faster"),
        "camera_slower" => L.T("Slower"),
        "camera_reset" => L.T("Speed back to its start"),
        _ => id,
    };

    ModKeys? Load()
    {
        if (_game() is not { } g || ModKeys.Load(Extras.ModDir(g), L.T("Extras")) is not { } k) return null;
        var mine = new ModKeys { Mod = k.Mod, Directory = k.Directory, Kind = k.Kind };
        mine.Actions.AddRange(k.Actions.Select(a => new KeyAction { Id = a.Id, Default = a.Default, User = a.User, Description = KeyText(a.Id) }));
        return mine;
    }

    /// <summary>The keys of what is on, for the other mods' clash check.</summary>
    public IEnumerable<ModKeys> ActiveKeys()
    {
        if (_game() is not { } g || Load() is not { } k) yield break;
        var on = Extras.Wanted(_settings, g);
        var mine = new ModKeys { Mod = k.Mod, Directory = k.Directory, Kind = k.Kind };
        mine.Actions.AddRange(k.Actions.Where(_ => on.Contains(Extras.FreeCamera)));
        if (mine.Actions.Count > 0) yield return mine;
    }

    /// <summary>Copies the livery pictures again (a picture was made or removed, the cars were read).</summary>
    public void SyncPictures()
    {
        if (!_settings.ExtraCarPictures || _game() is not { } g || _pictures() is not { } list) return;
        try { Extras.Apply(g, _settings, pictures: list); }
        catch (Exception ex) { Status = L.F("Error: {0}", ex.Message); }
    }

    /// <summary>Puts the add-ons in the game as they are set, and reads their keys again.</summary>
    public void Reload()
    {
        Status = "";
        if (_game() is { } g)
            try
            {
                Extras.Apply(g, _settings, pictures: _pictures());
                _freeCam.Note = _settings.ExtraFreeCamera && Extras.OwnFreeCam(g)
                    ? L.T("Your FreeCam mod is on and does the same: this one stays off until you switch that mod off.") : "";
            }
            catch (Exception ex) { Status = L.F("Error: {0}", ex.Message); }
        Keys?.Stop();
        Keys = Load() is { } k ? new Ue4ssKeysViewModel(k, _otherKeys, _restart) : null;
        if (Keys != null) Keys.PropertyChanged += (s, e) => { if (e.PropertyName == nameof(Ue4ssKeysViewModel.Status) && s == Keys) Status = Keys!.Status; };
        foreach (var i in Items) i.Update(Keys);
        Raise(nameof(HasUe4ss)); Raise(nameof(NoUe4ss));
    }
}
