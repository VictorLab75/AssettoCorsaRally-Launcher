using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Input;
using AcrLauncher.Core;
using Avalonia.Threading;

namespace AcrLauncher.App;

/// <summary>An axis of a plugged-in controller, live: its bar and the game actions bound to it.</summary>
public sealed class AxisRow(HidController device, HidAxis axis, string bound) : Observable
{
    public string Label => L.F("Axis {0}", axis.Number) + " · " + axis.UsageName;
    public string Bound => bound;
    public bool HasBound => bound.Length > 0;
    public double Value { get; private set; }
    public double BarWidth => Math.Round(Value * 180);
    public string ValueText => axis.IsHat ? Value.ToString("0", CultureInfo.CurrentCulture) : (Value * 100).ToString("0", CultureInfo.CurrentCulture) + " %";
    internal void Poll()
    {
        var v = device.Value(axis);
        if (axis.IsHat) v = Math.Clamp(v / 8.0, 0, 1);
        if (Math.Abs(v - Value) < 0.002) return;
        Value = v; Raise(nameof(Value)); Raise(nameof(BarWidth)); Raise(nameof(ValueText));
    }
}

/// <summary>A button of a plugged-in controller, live.</summary>
public sealed class ButtonDot(HidController device, int number, string bound) : Observable
{
    public string Number => number.ToString(CultureInfo.InvariantCulture);
    public string Tip => bound.Length > 0 ? L.F("Button {0}: {1}", number, bound) : L.F("Button {0}", number);
    public bool IsBound => bound.Length > 0;
    public bool IsDown { get; private set; }
    internal void Poll()
    {
        var d = device.IsPressed(number);
        if (d == IsDown) return;
        IsDown = d; Raise(nameof(IsDown));
    }
}

public sealed class DeviceCard
{
    public required HidController Device { get; init; }
    public string Name => Device.Product;
    public string Id => Device.Id;
    public required IReadOnlyList<AxisRow> Axes { get; init; }
    public required IReadOnlyList<ButtonDot> Buttons { get; init; }
    public string Sub => L.F("{0} · {1} axes · {2} buttons", Device.Id, Device.Axes.Count, Device.Buttons.Count);
}

public sealed record BindingRow(string Action, string Input);

public sealed class BindingGroup
{
    public required string Device { get; init; }
    public required IReadOnlyList<BindingRow> Rows { get; init; }
}

public sealed record SettingRow(string Name, string Value);

public sealed class InputProfileItem(DevicesViewModel owner, string name, string sub)
{
    public string Name => name;
    public string Sub => sub;
    public ICommand Restore => new Command(() => owner.RestoreProfile(name));
    public ICommand Delete => new Command(() => owner.DeleteProfile(name));
}

/// <summary>
/// Devices page: the game controllers plugged in, live (axes and buttons, with the game actions bound to each), the
/// game's current bindings and wheel settings (read from its saves, never written), control profiles (copies of the
/// game's input files) and the wheel button that restarts the stage.
/// </summary>
public sealed class DevicesViewModel : Observable, IDisposable
{
    readonly LauncherSettings _settings;
    readonly Func<bool> _gameRunning;
    readonly DispatcherTimer _timer;
    List<HidController> _open = [];
    List<InputBinding> _bindings = [];

    public DevicesViewModel(LauncherSettings settings, Func<bool> gameRunning)
    {
        _settings = settings;
        _gameRunning = gameRunning;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _timer.Tick += (_, _) => Poll();
    }

    public ObservableCollection<DeviceCard> Devices { get; } = [];
    public ObservableCollection<BindingGroup> Bindings { get; } = [];
    public ObservableCollection<SettingRow> Wheel { get; } = [];
    public ObservableCollection<InputProfileItem> Profiles { get; } = [];
    public bool NoDevices => Devices.Count == 0;
    public string BindingsTitle { get; private set { field = value; Raise(); } } = "";
    public string BindingsNote { get; private set { field = value; Raise(); } } = "";
    public string WheelNote { get; private set { field = value; Raise(); } } = "";
    public string Status { get; private set { field = value; Raise(); } } = "";

    /// <summary>The page is on screen: devices are read live; off screen they're closed (but the restart watcher).</summary>
    public bool Active
    {
        get;
        set
        {
            if (value == field) return;
            field = value;
            if (value) Reload(); else Close();
        }
    }

    public ICommand Refresh => new Command(Reload);

    void Reload()
    {
        Close();
        List<HidController> list;
        try { list = HidInput.List(); } catch (Exception ex) { Status = ex.Message; list = []; }
        _open = list;
        ReadSaves();
        ReloadProfiles();
        foreach (var d in list)
        {
            d.Start();
            Devices.Add(new DeviceCard
            {
                Device = d,
                Axes = d.Axes.Select(a => new AxisRow(d, a, Bound(d.Id, "Axis" + a.Number))).ToList(),
                Buttons = d.Buttons.Select(b => new ButtonDot(d, b, Bound(d.Id, "Button" + b))).ToList(),
            });
        }
        Raise(nameof(NoDevices));
        _timer.Start();
    }

    string Bound(string id, string input) => string.Join(", ", _bindings
        .Where(b => string.Equals(b.Usb, id, StringComparison.OrdinalIgnoreCase) && string.Equals(b.UsbInput, input, StringComparison.OrdinalIgnoreCase))
        .Select(b => b.Action).Distinct(StringComparer.OrdinalIgnoreCase));

    void Close()
    {
        _timer.Stop();
        foreach (var d in _open) d.Dispose();
        _open = [];
        Devices.Clear();
        Raise(nameof(NoDevices));
    }

    void Poll()
    {
        foreach (var c in Devices)
        {
            foreach (var a in c.Axes) a.Poll();
            foreach (var b in c.Buttons) b.Poll();
        }
    }

    void ReadSaves()
    {
        Bindings.Clear();
        var b = InputSaves.ReadBindings();
        _bindings = b?.Bindings ?? [];
        if (b == null)
        {
            BindingsTitle = L.T("BINDINGS");
            BindingsNote = L.T("The game's bindings file was not found or could not be read.");
        }
        else
        {
            BindingsTitle = L.F("BINDINGS · PROFILE {0}", b.Value.Profile.ToUpperInvariant());
            BindingsNote = L.T("Read from the game's save; change them in the game's options.");
            foreach (var g in _bindings.Where(x => x.Key != "None").GroupBy(x => x.Usb ?? x.DeviceText))
            {
                var plugged = _open.FirstOrDefault(d => d.Id.Equals(g.Key, StringComparison.OrdinalIgnoreCase));
                Bindings.Add(new BindingGroup
                {
                    Device = g.First().Usb == null ? L.T(g.Key) : plugged != null ? $"{plugged.Product} ({g.Key})" : L.F("USB device {0} (not plugged in)", g.Key),
                    Rows = g.Select(x => new BindingRow(x.Action, x.UsbInput ?? x.Key)).ToList(),
                });
            }
        }
        Wheel.Clear();
        var w = InputSaves.ReadWheelSettings();
        if (w == null) WheelNote = L.T("The wheel settings were not found in the game's save.");
        else
        {
            WheelNote = L.T("Read from the game's save; change them in the game's options.");
            foreach (var (n, v) in w) Wheel.Add(new SettingRow(Pretty(n), v));
        }
    }

    /// <summary>"bInvertGasAxis" → "Invert gas axis".</summary>
    static string Pretty(string field)
    {
        var s = field.StartsWith('b') && field.Length > 1 && char.IsUpper(field[1]) ? field[1..] : field;
        s = Regex.Replace(s, "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant();
        return char.ToUpperInvariant(s[0]) + s[1..];
    }

    // --- profiles ---
    public string ProfileName { get; set { field = value; Raise(); } } = "";

    void ReloadProfiles()
    {
        Profiles.Clear();
        foreach (var (name, saved, files) in InputProfiles.List())
            Profiles.Add(new InputProfileItem(this, name, L.N(files, "{0} file", "{0} files") + " · " + saved.ToString("g", CultureInfo.CurrentCulture)));
        Raise(nameof(HasProfiles));
    }

    public bool HasProfiles => Profiles.Count > 0;

    public ICommand SaveProfile => new Command(() =>
    {
        try
        {
            var err = InputProfiles.Save(ProfileName);
            Status = err ?? L.F("The game's controls are kept as \"{0}\".", InputProfiles.CleanName(ProfileName));
            if (err == null) ProfileName = "";
        }
        catch (Exception ex) { Status = ex.Message; }
        ReloadProfiles();
    });

    internal void RestoreProfile(string name)
    {
        try
        {
            var err = InputProfiles.Restore(name);
            Status = err ?? L.F("\"{0}\" is back in the game: it uses it from its next start. The files it replaced are kept next to them (.launcher-before-restore).", name);
        }
        catch (Exception ex) { Status = ex.Message; }
        ReadSaves();
    }

    internal void DeleteProfile(string name)
    {
        try { InputProfiles.Delete(name); Status = L.F("\"{0}\" deleted.", name); }
        catch (Exception ex) { Status = ex.Message; }
        ReloadProfiles();
    }

    public void Dispose() => Close();
}

/// <summary>The wheel button that restarts the stage (Settings, Extras). The controllers are read only while one is being picked.</summary>
public sealed class RestartButtonViewModel(LauncherSettings settings) : Observable, IDisposable
{
    List<HidController> _open = [];
    readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
    bool _capturing;

    /// <summary>Set by the main view model: puts the mod in the game (it does the restart).</summary>
    public Func<string>? InstallMod { get; set; }
    public event Action? Changed;

    public string Status { get; private set { field = value; Raise(); } } = "";
    public bool HasButton => settings.RestartButton != null;
    public string Text => _capturing ? L.T("Press the button on your wheel…") :
        settings.RestartDevice is { } dev && settings.RestartButton is { } b
            ? L.F("Button {0} on {1}", b, _names.GetValueOrDefault(dev, dev))
            : L.T("No wheel button.");

    /// <summary>The Settings page is on screen (the device's name is looked up) or not (a pick under way ends).</summary>
    public bool Active
    {
        set
        {
            if (!value) { Stop(); return; }
            Status = "";
            if (settings.RestartDevice is not { } id || _names.ContainsKey(id)) return;
            Task.Run(() =>
            {
                try
                {
                    var all = HidInput.List();
                    var name = all.FirstOrDefault(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Product;
                    foreach (var d in all) d.Dispose();
                    if (name is { Length: > 0 }) Dispatcher.UIThread.Post(() => { _names[id] = name; Raise(nameof(Text)); });
                }
                catch (Exception e) { App.LogError(e); }
            });
        }
    }

    public ICommand Pick => new Command(() =>
    {
        Stop();
        try { _open = HidInput.List(); } catch (Exception ex) { Status = ex.Message; return; }
        if (_open.Count == 0) { Status = L.T("No game controller is plugged in."); return; }
        Status = "";
        _capturing = true;
        foreach (var d in _open) { d.ButtonDown += OnButtonDown; d.Start(); }
        Raise(nameof(Text));
    });

    public ICommand Clear => new Command(() =>
    {
        Stop();
        settings.RestartDevice = null; settings.RestartButton = null;
        Save();
    });

    void Stop()
    {
        foreach (var d in _open) { d.ButtonDown -= OnButtonDown; d.Dispose(); }
        _open = [];
        if (!_capturing) return;
        _capturing = false;
        Raise(nameof(Text));
    }

    void OnButtonDown(HidController d, int button) => Dispatcher.UIThread.Post(() =>
    {
        if (!_capturing) return;
        if (d.Product is { Length: > 0 } name) _names[d.Id] = name;
        settings.RestartDevice = d.Id; settings.RestartButton = button;
        Stop();
        Save();
    });

    void Save()
    {
        try
        {
            settings.Save();
            var done = settings.RestartButton != null ? InstallMod?.Invoke() ?? "" : "";
            Status = (settings.RestartButton == null ? L.T("No wheel button for restart.") :
                         L.T("While the game runs, the launcher presses Restart for you when you push it (keep the launcher open).")) +
                     (done != "" ? " " + char.ToUpper(done[0], CultureInfo.CurrentCulture) + done[1..] + "." : "");
        }
        catch (Exception ex) { Status = ex.Message; }
        Raise(nameof(Text)); Raise(nameof(HasButton));
        Changed?.Invoke();
    }

    public void Dispose() => Stop();
}

/// <summary>
/// Watches the wheel button set for restart: whenever the launcher runs and that device is plugged in, its reports
/// are read; a press while the game runs writes the restart flag the mod picks up. Re-checks the device every few
/// seconds (plugged in later, unplugged).
/// </summary>
public sealed class RestartWatcher : IDisposable
{
    readonly LauncherSettings _settings;
    readonly Func<bool> _gameRunning;
    readonly Timer _timer;
    HidController? _device;
    string? _for;
    int _checks;
    readonly object _lock = new();

    public RestartWatcher(LauncherSettings settings, Func<bool> gameRunning)
    {
        _settings = settings;
        _gameRunning = gameRunning;
        _timer = new Timer(_ => Check(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5));
    }

    /// <summary>The button setting changed: open the right device now.</summary>
    public void Changed() => ThreadPool.QueueUserWorkItem(_ => Check());

    void Check()
    {
        // a timer thread: an exception here would end the launcher
        try { CheckCore(); } catch (Exception e) { App.LogError(e); }
    }

    void CheckCore()
    {
        lock (_lock)
        {
            var want = _settings.RestartDevice is { } d && _settings.RestartButton != null ? d : null;
            if (want == null) { Drop(); return; }
            // reading: look again only now and then (unplugged and plugged back in gets a new handle)
            // not reading: it was switched off or couldn't be opened, so it is opened again
            if (_device != null && _for == want && _device.Reading &&
                (++_checks % 6 != 0 || HidInput.List().Any(x => x.Path == _device.Path))) return;
            Drop();
            var dev = HidInput.List().FirstOrDefault(x => x.Id.Equals(want, StringComparison.OrdinalIgnoreCase));
            if (dev == null) return;
            dev.ButtonDown += OnDown;
            dev.Start();
            _device = dev; _for = want;
        }
    }

    void OnDown(HidController d, int button)
    {
        if (button != _settings.RestartButton || !d.Id.Equals(_settings.RestartDevice, StringComparison.OrdinalIgnoreCase)) return;
        if (!_gameRunning()) return;
        try { RestartKey.Signal(); } catch (IOException) { }
    }

    void Drop()
    {
        if (_device == null) return;
        _device.ButtonDown -= OnDown;
        _device.Dispose();
        _device = null; _for = null;
    }

    public void Dispose()
    {
        _timer.Dispose();
        lock (_lock) Drop();
    }
}
