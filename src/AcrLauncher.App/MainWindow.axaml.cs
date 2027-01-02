using AcrLauncher.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Platform.Storage;

namespace AcrLauncher.App;

public partial class MainWindow : Window
{
    /// <summary>The window: the pages and shared templates hand it the clicks that are its own.</summary>
    internal static MainWindow Current { get; private set; } = null!;

    public MainWindow()
    {
        Current = this;
        InitializeComponent();
        // maximized, Windows puts the frame's edge off screen: keep the page inside what shows
        PropertyChanged += (_, e) => { if (e.Property == OffScreenMarginProperty || e.Property == WindowStateProperty) Padding = WindowState == WindowState.Maximized ? OffScreenMargin : default; };
        // a small window draws everything smaller instead of letting it overlap
        PropertyChanged += (_, e) => { if (e.Property == ClientSizeProperty || e.Property == PaddingProperty) FitWindow(); };
        PropertyChanged += (_, e) => { if (e.Property == WindowStateProperty && WindowState != WindowState.Minimized) _shownAs = WindowState; };
        FitWindow();
        DataContextChanged += (_, _) => OnVm();
        // Esc in a search box with something typed clears it (and only that); Ctrl+F: the search bar
        AddHandler(KeyDownEvent, OnSearchKeys, RoutingStrategies.Tunnel);
        SearchBar.GotFocus += (_, _) => { if (DataContext is MainViewModel m) m.Search.Active = true; };
        // Esc steps back out of Home's pop-ups.
        KeyDown += (_, e) =>
        {
            // the boxes over the window, the topmost first: Esc closes them (a download or a render goes on)
            if (e.Key == Avalonia.Input.Key.Escape && DataContext is MainViewModel top && (top.HasCloseBox || top.Content.SetupPromptVisible))
            {
                (top.CloseBox?.Cancel ?? top.Content.SetupPromptLaterCommand).Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Avalonia.Input.Key.Escape && DataContext is MainViewModel m && (m.CarStudio?.PromptOpen == true || m.HasDeleteBox || m.Content.HasLiveryBox))
            {
                (m.CarStudio?.PromptOpen == true ? m.CarStudio.ClosePrompt : m.DeleteBox?.Close ?? m.Content.LiveryBox!.Close).Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Avalonia.Input.Key.Escape && DataContext is MainViewModel { Report.IsOpen: true } rv)
            {
                rv.Report.Close.Execute(null);
                e.Handled = true;
            }
            // the box that edits names: Enter saves, Esc leaves
            else if (e.Key is Avalonia.Input.Key.Escape or Avalonia.Input.Key.Enter && DataContext is MainViewModel { Content.Editor: { } editor })
            {
                (e.Key == Avalonia.Input.Key.Enter ? editor.Save : editor.Close).Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Avalonia.Input.Key.Escape && DataContext is MainViewModel { Install.Visible: true } iv)
            {
                iv.Install.CancelCommand.Execute(null); // does nothing while it installs
                e.Handled = true;
            }
            else if (e.Key == Avalonia.Input.Key.Escape && DataContext is MainViewModel { IsPacenotes: true } nv && (nv.Pacenotes.PickerOpen || nv.Pacenotes.CopyOpen || nv.Pacenotes.LeaveOpen))
            {
                (nv.Pacenotes.LeaveOpen ? nv.Pacenotes.LeaveCancel : nv.Pacenotes.CopyOpen ? nv.Pacenotes.CloseCopy : nv.Pacenotes.ClosePicker).Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Avalonia.Input.Key.Escape && DataContext is MainViewModel { Home.IsOverlay: true } vm)
            {
                vm.Home.Close.Execute(null);
                e.Handled = true;
            }
            // Ctrl+Space: start / stop saying a call on the Pacenotes page
            else if (e.Key == Avalonia.Input.Key.Space && e.KeyModifiers == Avalonia.Input.KeyModifiers.Control
                     && DataContext is MainViewModel { IsPacenotes: true } pv && pv.Pacenotes.Voice.CanSpeak)
            {
                pv.Pacenotes.Voice.ToggleListen.Execute(null);
                e.Handled = true;
            }
        };
        // Pacenotes: the arrow keys step through the calls (left / down: back, up / right: on), unless typing
        AddHandler(KeyDownEvent, OnPacenoteArrows, RoutingStrategies.Tunnel);
        // UE4SS Keys panel: while a key waits to be picked, every key press goes to it (first, before any button or page)
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (KeysWaiting is { } k && k.OnKeyDown(e.Key, e.KeyModifiers))
                e.Handled = true;
        }, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (KeysWaiting is { } k && k.OnKeyUp(e.Key))
                e.Handled = true;
        }, RoutingStrategies.Tunnel);
        // the mods button: a right click or a long press unfolds its pages
        ModsButton.AddHandler(PointerPressedEvent, OnModsPressed, RoutingStrategies.Tunnel);
        ModsButton.AddHandler(PointerReleasedEvent, (_, _) => _modsHold?.Stop(), RoutingStrategies.Tunnel);
        ModsButton.ContextRequested += (_, e) => { UnfoldMods(); e.Handled = true; };
        // an archive or folder dropped anywhere: what it holds is offered for install
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        Closing += AskBeforeClosing;
    }

    WindowState _shownAs;

    /// <summary>To the front, as it was before it was minimized.</summary>
    internal void ComeForward()
    {
        if (WindowState == WindowState.Minimized) WindowState = _shownAs;
        Activate();
    }

    bool _closeNow;

    /// <summary>Edits not saved, or mods being moved: the box asks first. Never holds up Windows shutting down.</summary>
    void AskBeforeClosing(object? s, WindowClosingEventArgs e)
    {
        if (e.CloseReason is WindowCloseReason.OSShutdown) { CrashWatch.End(); ActionLog.Add("Windows is closing"); } // it may not wait for the rest
        if (_closeNow || e.CloseReason is WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown || DataContext is not MainViewModel vm) return;
        FocusManager?.ClearFocus(); // a box still being typed in counts
        if (vm.MayClose(() => { _closeNow = true; Close(); })) return;
        e.Cancel = true;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; // closed from the taskbar: the box must be seen
        Activate();
    }

    /// <summary>The smallest size the pages are laid out for.</summary>
    const double DesignWidth = 1280, DesignHeight = 800;

    void FitWindow()
    {
        var w = ClientSize.Width - Padding.Left - Padding.Right;
        var h = ClientSize.Height - Padding.Top - Padding.Bottom;
        if (w <= 0 || h <= 0) return;
        var s = Math.Min(1, Math.Min(w / DesignWidth, h / DesignHeight));
        Scaler.LayoutTransform = s < 1 ? new Avalonia.Media.ScaleTransform(s, s) : null;
        // Windows' title bar and its buttons keep their size
        PageGrid.RowDefinitions[0].Height = new Avalonia.Controls.GridLength(36 / s);
        TitleBar.Margin = new Avalonia.Thickness(24, 0, 150 / s, 0);
    }

#pragma warning disable CS0618 // IDataObject: Avalonia 11's drop data (DataTransfer comes with 12)
    static List<string> DroppedPaths(DragEventArgs e) =>
        e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList() ?? [];
#pragma warning restore CS0618

    void OnDragOver(object? s, DragEventArgs e) => e.DragEffects = DroppedPaths(e).Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;

    void OnDrop(object? s, DragEventArgs e)
    {
        var paths = DroppedPaths(e);
        if (paths.Count == 0) return;
        Vm.Home.CloseAll.Execute(null);
        _ = Vm.Install.OpenAsync(paths);
        e.Handled = true;
    }

    /// <summary>The keys panel waiting for a key press: a UE4SS mod's, or the extras' in Settings.</summary>
    Ue4ssKeysViewModel? KeysWaiting => DataContext switch
    {
        MainViewModel { IsUe4ss: true, Ue4ssKeys: { Capturing: not null } k } => k,
        MainViewModel { IsSettings: true, Extras.Keys: { Capturing: not null } k } => k,
        _ => null,
    };

    void OnSearchKeys(object? s, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel vm || KeysWaiting != null) return;
        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            SearchBar.Focus();
            SearchBar.SelectAll();
            e.Handled = true;
            return;
        }
        if (FocusManager?.GetFocusedElement() is not TextBox box || !box.Classes.Contains("search")) return;
        if (box == SearchBar && e.Key is Key.Down or Key.Up && vm.Search.IsOpen)
        {
            if (vm.Search.Step(e.Key == Key.Down ? 1 : -1) is { } hit)
                SearchList.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.DataContext == hit)?.BringIntoView();
            e.Handled = true;
        }
        else if (box == SearchBar && e.Key == Key.Enter) { vm.Search.OpenSelected(); e.Handled = true; }
        else if (e.Key == Key.Escape && !string.IsNullOrEmpty(box.Text)) { box.Text = ""; e.Handled = true; }
        else if (e.Key == Key.Escape && box == SearchBar) { vm.Search.Close(); e.Handled = true; }
    }

    void OnSearchAway(object? s, PointerPressedEventArgs e) => Vm.Search.Close();

    /// <summary>Connects the view model's calls for the window (once it is set).</summary>
    void OnVm()
    {
        if (DataContext is not MainViewModel vm) return;
        vm.Search.IconOf = k => this.TryFindResource(k, out var g) ? g as Avalonia.Media.Geometry : null;
        vm.Search.Closed += () => { if (SearchBar.IsFocused) FocusManager?.ClearFocus(); };
        vm.ShowSetting += ShowSetting;
        vm.Content.Unseen += () => LazyPage.LetGoOfHidden(this);
        // another window used for two minutes: the same as when the game starts
        var away = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        away.Tick += (_, _) => { away.Stop(); vm.Content.GiveBackUnseen(); };
        Deactivated += (_, _) => away.Start();
        Activated += (_, _) => away.Stop();
    }

    /// <summary>Scrolls the settings page to a box and outlines it. After the page is shown: that is when it is built.</summary>
    void ShowSetting(string name) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if ((SettingsHost.Content as Control)?.FindControl<Control>(name) is not { } box) return;
        box.BringIntoView();
        _ = FlashAsync(box);
    }, Avalonia.Threading.DispatcherPriority.Background);

    /// <summary>Opens on a page ("--tab home|events|setups|cars|stages|content|mods|ue4ss|settings"), e.g. for checks and
    /// screenshots; "home:location|cars|weather|leaderboard|assists|race" opens one of Home's pop-ups.</summary>
    public void SelectTab(string name)
    {
        var parts = name.ToLowerInvariant().Split(':', 2);
        Vm.Go(parts[0] switch
        {
            "content" or "library" => "cars",
            "pak" or "pakmods" => "mods",
            var n => n,
        });
        if (parts.Length == 2) Vm.Home.Open(parts[1]);
    }

    void OnPacenoteArrows(object? s, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || DataContext is not MainViewModel { IsPacenotes: true } vm || !vm.Pacenotes.TakesArrows) return;
        var by = e.Key switch { Key.Left or Key.Down => -1, Key.Right or Key.Up => 1, _ => 0 };
        if (by == 0) return;
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (focused is TextBox or ComboBox or Slider or NumericUpDown) return;
        vm.Pacenotes.Step(by);
        e.Handled = true;
    }

    MainViewModel Vm => (MainViewModel)DataContext!;
    internal void OnNav(object? s, RoutedEventArgs e) { if (s is Control { Tag: string page }) { Vm.Home.CloseAll.Execute(null); Vm.Go(page); } }

    /// <summary>The links at the bottom of the rail, in the browser.</summary>
    void OnCommunity(object? s, RoutedEventArgs e) =>
        CatalogRow.Browse(s is Control { Tag: "patreon" } ? UpdateCheck.PatreonPage : UpdateCheck.DiscordInvite);

    /// <summary>The prompt over the window: Settings, scrolled to the box that is needed now (Oodle first, then mappings).</summary>
    void OnGoToMappings(object? s, RoutedEventArgs e)
    {
        Vm.Content.CloseSetupPrompt();
        Vm.Home.CloseAll.Execute(null);
        Vm.Go("settings");
        ShowSetting(Vm.Content.OodleMissing ? "ReadingBox" : "MakeMappingsBox");
    }

    /// <summary>Outlines a box in red for a few seconds, then fades the outline out.</summary>
    static async Task FlashAsync(Control box)
    {
        box.Classes.Add("flash");
        await Task.Delay(3500);
        box.Classes.Remove("flash");
    }
    internal void OnLiveryMenu(object? s, RoutedEventArgs e) { if (s is Control { DataContext: CarTile tile }) _ = Vm.Home.LoadLiveryIconsAsync(tile); }

    static readonly FilePickerFileType PictureFiles = new(L.T("Pictures"))
        { Patterns = AcrLauncher.Core.CustomImages.Extensions.Select(x => "*" + x).ToList() };

    async Task<string?> PickPicture(string title)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, AllowMultiple = false, FileTypeFilter = [PictureFiles],
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    async void OnEditorPicturePick(object? s, RoutedEventArgs e)
    {
        if (Vm.Content.Editor?.Picture is { } p && await PickPicture(p.PickTitle) is { } f) await p.Set(f);
    }
    internal void OnLiveryPictures(object? s, RoutedEventArgs e)
    {
        if (s is not Control { DataContext: LiveryItem item }) return;
        OnFlyoutChoice(s, e);
        Vm.Home.OpenLiveryPictures(item);
    }
    async void OnLiveryIconPick(object? s, RoutedEventArgs e)
    {
        if (Vm.Content.LiveryBox is { } b && await PickPicture(L.F("Icon for {0}", b.Livery)) is { } f) await b.SetIcon(f);
    }
    async void OnLiveryPicturePick(object? s, RoutedEventArgs e)
    {
        if (Vm.Content.LiveryBox is { } b && await PickPicture(L.F("Picture for {0}", b.Livery)) is { } f) await b.SetPicture(f);
    }

    // --- small pop-up lists: a pick closes them ---
    Avalonia.Controls.Primitives.FlyoutBase? _flyout;
    internal void OnFlyoutOpened(object? s, EventArgs e) => _flyout = s as Avalonia.Controls.Primitives.FlyoutBase;
    /// <summary>After the button's own command has run.</summary>
    internal void OnFlyoutChoice(object? s, RoutedEventArgs e)
    {
        var f = _flyout;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => f?.Hide());
    }

    // --- the mods button of the rail ---
    Avalonia.Threading.DispatcherTimer? _modsHold;
    bool _modsHeld;

    void OnModsPressed(object? s, PointerPressedEventArgs e)
    {
        _modsHeld = false;
        if (!e.GetCurrentPoint(ModsButton).Properties.IsLeftButtonPressed) return;
        if (_modsHold == null)
        {
            _modsHold = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            _modsHold.Tick += (_, _) =>
            {
                _modsHold.Stop();
                if (!ModsButton.IsPointerOver) return;
                _modsHeld = true; // the release that follows is not a click
                UnfoldMods();
            };
        }
        _modsHold.Stop();
        _modsHold.Start();
    }
    void UnfoldMods() => Avalonia.Controls.Primitives.FlyoutBase.ShowAttachedFlyout(ModsButton);
    void OnModsUnfold(object? s, RoutedEventArgs e) => UnfoldMods();
    void OnModsClick(object? s, RoutedEventArgs e)
    {
        _modsHold?.Stop();
        if (_modsHeld) { _modsHeld = false; return; }
        OnNav(s, e);
    }
    void OnModsPage(object? s, RoutedEventArgs e) { OnFlyoutChoice(s, e); OnNav(s, e); }
}
