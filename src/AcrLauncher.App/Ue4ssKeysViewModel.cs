using System.Collections.ObjectModel;
using System.Windows.Input;
using AcrLauncher.Core;
using Avalonia.Input;
using Avalonia.Threading;

namespace AcrLauncher.App;

/// <summary>
/// The Keys panel of a UE4SS mod that has a keys.txt: its actions, their keys, key capture, reset and the
/// clash check against the other enabled mods. A mod that reads wheel buttons takes those too (Windows: elsewhere the
/// launcher sees no wheel, and the panel asks for keys only). Every change is written to keys-user.txt at once; the mod reads it at the
/// next game start.
/// </summary>
public sealed class Ue4ssKeysViewModel : Observable
{
    readonly ModKeys _keys;
    readonly Func<IEnumerable<ModKeys>> _enabledOthers;
    readonly Func<KeyCombo?> _restart;

    public Ue4ssKeysViewModel(ModKeys keys, Func<IEnumerable<ModKeys>> enabledOthers, Func<KeyCombo?> restart)
    {
        _keys = keys;
        _enabledOthers = enabledOthers;
        _restart = restart;
        foreach (var a in keys.Actions) Rows.Add(new KeyRowItem(this, a));
        Status = CanWheel ? L.T("Click a key to change it, for a key or a wheel button. Used from the next game start.")
            : L.T("Click a key to change it. Used from the next game start.");
        Check();
    }

    /// <summary>Wheel buttons can be picked here: the mod reads them, and the launcher sees wheels on this system.</summary>
    public bool CanWheel => _keys.Wheel && OperatingSystem.IsWindows();

    public string Title => L.F("{0} keys", _keys.Mod);
    public string KindNote => _keys.Kind switch
    {
        KeysKind.Core => L.T("The probe hub: these keys switch the probes and work all the time."),
        KeysKind.Hub => L.T("A probe of the hub: its keys act only while the hub has it active, so hub probes may share keys."),
        KeysKind.Yields => L.T("Always on, but quiet on a key the hub's active probe uses."),
        _ => "",
    };
    public bool HasKindNote => KindNote.Length > 0;
    public ObservableCollection<KeyRowItem> Rows { get; } = [];
    public string Status { get; private set { field = value; Raise(); } } = "";
    public bool AnyChanged => Rows.Any(r => !r.Action.IsDefault);
    public ICommand ResetAll => new Command(() =>
    {
        foreach (var r in Rows) r.Action.User = null;
        Save(L.T("All keys back to the mod's defaults."));
    });

    /// <summary>The row waiting for a key press (null: none).</summary>
    public KeyRowItem? Capturing { get; private set; }
    bool _adding;

    internal void StartCapture(KeyRowItem row, bool add)
    {
        EndCapture();
        Capturing = row;
        _adding = add;
        row.SetCapturing(true);
        if (CanWheel) OpenWheels();
        Status = _open.Count > 0 ? L.T("Press the key (with Ctrl, Shift or Alt if wanted) or a wheel button; Esc cancels.")
            : L.T("Press the key (with Ctrl, Shift or Alt if wanted); Esc cancels.");
    }

    List<HidController> _open = [];
    DateTime _since;

    void OpenWheels()
    {
        List<HidController> all;
        try { all = HidInput.List(); } catch (Exception ex) { App.LogError(ex); return; }
        _open = all.Where(d => !d.IsXboxPad && d.Buttons.Count > 0).ToList();
        foreach (var d in all.Except(_open)) d.Dispose();
        _since = DateTime.UtcNow;
        foreach (var d in _open) { d.ButtonDown += OnWheelButton; d.Start(); }
    }

    void CloseWheels()
    {
        foreach (var d in _open) { d.ButtonDown -= OnWheelButton; d.Dispose(); }
        _open = [];
    }

    void OnWheelButton(HidController d, int button)
    {
        // a button already down when reading starts (a gear engaged on a shifter) is not a press
        if (DateTime.UtcNow - _since < TimeSpan.FromMilliseconds(300)) return;
        Dispatcher.UIThread.Post(() => { if (Capturing != null && _open.Contains(d)) Take(new KeyCombo(Ue4ssKeys.WheelKey(d.Id, button), [])); });
    }

    /// <summary>The panel goes away (another page, another mod): a wait for a key ends.</summary>
    public void Stop()
    {
        if (Capturing == null) return;
        EndCapture();
        Status = L.T("Cancelled.");
    }

    void EndCapture()
    {
        CloseWheels();
        Capturing?.SetCapturing(false);
        Capturing = null;
    }

    Key _heldModifier = Key.None;

    /// <summary>A key went down while a row waits: a modifier alone waits for its release, Esc cancels, anything else is
    /// the new key. Returns true when the key was used here.</summary>
    public bool OnKeyDown(Key key, KeyModifiers mods)
    {
        if (Capturing == null) return false;
        if (key == Key.Escape) { EndCapture(); Status = L.T("Cancelled."); return true; }
        if (ModifierName(key) != null) { _heldModifier = key; return true; }
        _heldModifier = Key.None;
        var name = KeyName(key);
        if (name == null) { Status = L.T("The game's add-on (UE4SS) can't read that key: pick another."); return true; }
        var m = new List<string>();
        if (mods.HasFlag(KeyModifiers.Control)) m.Add("CONTROL");
        if (mods.HasFlag(KeyModifiers.Shift)) m.Add("SHIFT");
        if (mods.HasFlag(KeyModifiers.Alt)) m.Add("ALT");
        Take(new KeyCombo(name, m));
        return true;
    }

    /// <summary>A modifier released with no other key in between: it is the key itself (Shift alone, as the replay tool's pause).</summary>
    public bool OnKeyUp(Key key)
    {
        if (Capturing == null) return false;
        if (key == _heldModifier && ModifierName(key) is { } name) { _heldModifier = Key.None; Take(new KeyCombo(name, [])); }
        return true;
    }

    void Take(KeyCombo combo)
    {
        var row = Capturing!;
        EndCapture();
        var list = _adding ? row.Action.Combos.Where(c => c.Canon != combo.Canon).Append(combo).ToList() : [combo];
        row.Action.User = Ue4ssKeys.Spec(list);
        Save(L.F("{0}: {1}. Used from the next game start.", row.Description, row.Action.Pretty));
    }

    internal void Clear(KeyRowItem row)
    {
        EndCapture();
        row.Action.User = "NONE";
        Save(L.F("{0}: no key. Used from the next game start.", row.Description));
    }

    internal void Reset(KeyRowItem row)
    {
        EndCapture();
        row.Action.User = null;
        Save(L.F("{0}: back to {1}.", row.Description, row.Action.Pretty));
    }

    void Save(string status)
    {
        try
        {
            _keys.SaveUser();
            Status = status;
        }
        catch (Exception ex) { Status = L.F("Error: {0}", ex.Message); }
        Check();
    }

    /// <summary>Recomputes every row's keys and clashes (also when another mod is switched on or off).</summary>
    public void Check()
    {
        var clashes = Ue4ssKeys.Clashes(_keys, _enabledOthers(), _restart());
        foreach (var r in Rows) r.Update(clashes.Where(c => c.ActionId == r.Action.Id).ToList());
        Raise(nameof(AnyChanged));
    }

    static string? ModifierName(Key k) => k switch
    {
        Key.LeftShift or Key.RightShift => "SHIFT",
        Key.LeftCtrl or Key.RightCtrl => "CONTROL",
        Key.LeftAlt or Key.RightAlt => "ALT",
        _ => null,
    };

    /// <summary>Avalonia's key → UE4SS's Key name (null: one UE4SS doesn't have).</summary>
    public static string? KeyName(Key k)
    {
        if (k is >= Key.A and <= Key.Z) return k.ToString().ToUpperInvariant();
        if (k is >= Key.F1 and <= Key.F24) return k.ToString().ToUpperInvariant();
        string[] digits = ["ZERO", "ONE", "TWO", "THREE", "FOUR", "FIVE", "SIX", "SEVEN", "EIGHT", "NINE"];
        if (k is >= Key.D0 and <= Key.D9) return digits[k - Key.D0];
        if (k is >= Key.NumPad0 and <= Key.NumPad9) return "NUM_" + digits[k - Key.NumPad0];
        return k switch
        {
            Key.Add => "ADD", Key.Subtract => "SUBTRACT", Key.Multiply => "MULTIPLY", Key.Divide => "DIVIDE",
            Key.Decimal => "DECIMAL", Key.Separator => "SEPARATOR",
            Key.PageUp => "PAGE_UP", Key.PageDown => "PAGE_DOWN", Key.Home => "HOME", Key.End => "END",
            Key.Insert => "INS", Key.Delete => "DEL", Key.Left => "LEFT_ARROW", Key.Right => "RIGHT_ARROW",
            Key.Up => "UP_ARROW", Key.Down => "DOWN_ARROW", Key.Space => "SPACE", Key.Enter => "RETURN",
            Key.Back => "BACKSPACE", Key.Tab => "TAB", Key.Pause => "PAUSE", Key.CapsLock => "CAPS_LOCK",
            Key.NumLock => "NUM_LOCK", Key.Scroll => "SCROLL_LOCK", Key.PrintScreen => "PRINT_SCREEN",
            Key.OemSemicolon => "OEM_ONE", Key.OemPlus => "OEM_PLUS", Key.OemComma => "OEM_COMMA", Key.OemMinus => "OEM_MINUS",
            Key.OemPeriod => "OEM_PERIOD", Key.OemQuestion => "OEM_TWO", Key.OemTilde => "OEM_THREE",
            Key.OemOpenBrackets => "OEM_FOUR", Key.OemPipe => "OEM_FIVE", Key.OemCloseBrackets => "OEM_SIX",
            Key.OemQuotes => "OEM_SEVEN", Key.Oem8 => "OEM_EIGHT", Key.OemBackslash => "OEM_102",
            _ => null,
        };
    }
}

/// <summary>One action in the Keys panel.</summary>
public sealed class KeyRowItem(Ue4ssKeysViewModel owner, KeyAction action) : Observable
{
    public KeyAction Action => action;
    public string Description => action.Description.Length > 0 ? action.Description : action.Id;
    public string Keys => IsCapturing ? L.T("Press a key…") : action.Pretty;
    public bool IsCapturing { get; private set; }
    public bool IsDefault => action.IsDefault;
    public string DefaultTip => L.F("Back to the mod's default: {0}", Ue4ssKeys.Pretty(Ue4ssKeys.Parse(action.Default) ?? []));
    public string Clash { get; private set; } = "";
    public bool HasClash => Clash.Length > 0;
    public bool ClashIsError { get; private set; }
    public ICommand Change => new Command(() => owner.StartCapture(this, add: false));
    public ICommand AddKey => new Command(() => owner.StartCapture(this, add: true));
    public ICommand ClearKey => new Command(() => owner.Clear(this));
    public ICommand Reset => new Command(() => owner.Reset(this));

    internal void SetCapturing(bool on)
    {
        IsCapturing = on;
        Raise(nameof(IsCapturing));
        Raise(nameof(Keys));
    }

    internal void Update(List<KeyClash> clashes)
    {
        Clash = string.Join("\n", clashes.Select(Text));
        ClashIsError = clashes.Any(c => !c.WarningOnly);
        foreach (var p in new[] { nameof(Keys), nameof(IsDefault), nameof(Clash), nameof(HasClash), nameof(ClashIsError) }) Raise(p);
    }

    static string Text(KeyClash c) => c.Reason switch
    {
        KeyClashReason.SameMod => L.F("{0} is also: {1}", c.Combo.Pretty, c.With),
        KeyClashReason.OtherMod => L.F("{0} is also used by {1}", c.Combo.Pretty, c.With),
        KeyClashReason.Hub => L.F("{0} is the probe hub's: {1}", c.Combo.Pretty, c.With),
        KeyClashReason.BothHubProbes => L.F("{0} is also {1} (fine: only the active hub probe acts)", c.Combo.Pretty, c.With),
        KeyClashReason.Yields => L.F("{0} is also {1} (fine: this one keeps quiet while the hub probe acts)", c.Combo.Pretty, c.With),
        KeyClashReason.Steam => L.F("{0} is Steam's screenshot key", c.Combo.Pretty),
        KeyClashReason.QuickLaunchRestart => L.F("{0} is the quick launch restart key", c.Combo.Pretty),
        _ => c.With,
    };
}
