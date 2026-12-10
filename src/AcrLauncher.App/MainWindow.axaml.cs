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
    public MainWindow()
    {
        InitializeComponent();
#if PROTOTYPE
        // ACR Launcher Prototype: the icon with a red outline (the exe's icon is set by the project)
        Icon = new Avalonia.Controls.WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://AcrLauncher/Assets/app-prototype.ico")));
#endif
        // maximized, Windows puts the frame's edge off screen: keep the page inside what shows
        PropertyChanged += (_, e) => { if (e.Property == OffScreenMarginProperty || e.Property == WindowStateProperty) Padding = WindowState == WindowState.Maximized ? OffScreenMargin : default; };
        // Esc steps back out of Home's pop-ups.
        KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape && DataContext is MainViewModel { Home.IsOverlay: true } vm)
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
            if (DataContext is MainViewModel { IsUe4ss: true, Ue4ssKeys: { Capturing: not null } k } && k.OnKeyDown(e.Key, e.KeyModifiers))
                e.Handled = true;
        }, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (DataContext is MainViewModel { IsUe4ss: true, Ue4ssKeys: { Capturing: not null } k } && k.OnKeyUp(e.Key))
                e.Handled = true;
        }, RoutingStrategies.Tunnel);
        // the rally locations sit side by side: the wheel scrolls them sideways
        LocationScroll.AddHandler(PointerWheelChangedEvent, OnLocationWheel, RoutingStrategies.Tunnel);
        // setups: Tab goes value box → value box, or slider → slider, instead of through every control of a row
        SetupScroll.AddHandler(KeyDownEvent, OnSetupTab, RoutingStrategies.Tunnel);
        // an archive or folder dropped anywhere: what it holds is offered for install
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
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

    static readonly FilePickerFileType ModArchives = new(L.T("Mod archives"))
        { Patterns = AcrLauncher.Core.ModInstaller.ArchiveExtensions.Select(x => "*" + x).Concat(["*.pak", "*.utoc"]).ToList() };

    async void OnInstallPick(object? s, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T("Install mods"), AllowMultiple = true, FileTypeFilter = [ModArchives],
        });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0) await Vm.Install.OpenAsync(paths);
    }

    void OnLocationWheel(object? s, PointerWheelEventArgs e)
    {
        var delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;
        if (delta == 0) return;
        var max = Math.Max(0, LocationScroll.Extent.Width - LocationScroll.Viewport.Width);
        LocationScroll.Offset = new Vector(Math.Clamp(LocationScroll.Offset.X - delta * 120, 0, max), LocationScroll.Offset.Y);
        e.Handled = true;
    }

    void OnSetupTab(object? s, KeyEventArgs e)
    {
        if (e.Key != Key.Tab || e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift)) return;
        var focused = FocusManager?.GetFocusedElement() as Visual;
        if (focused == null) return;
        // the chain the focused control belongs to: sliders, or the value boxes (typed values and on/off switches)
        var slider = focused as Slider ?? focused.FindAncestorOfType<Slider>();
        Control? current = slider ?? (Control?)(focused as NumericUpDown ?? focused.FindAncestorOfType<NumericUpDown>())
                           ?? focused as ToggleSwitch ?? focused.FindAncestorOfType<ToggleSwitch>();
        if (current == null) return;
        var chain = SetupScroll.GetVisualDescendants().OfType<Control>()
            .Where(c => (slider != null ? c is Slider : c is NumericUpDown or ToggleSwitch) && c.IsEffectivelyVisible && c.IsEffectivelyEnabled)
            .ToList();
        var i = chain.IndexOf(current);
        var next = i < 0 ? -1 : i + (e.KeyModifiers == KeyModifiers.Shift ? -1 : 1);
        if (next < 0 || next >= chain.Count) return; // past either end: Tab leaves the list as usual
        var target = chain[next];
        target.BringIntoView();
        if (target is NumericUpDown nud && nud.GetVisualDescendants().OfType<TextBox>().FirstOrDefault() is { } box)
        {
            box.Focus(NavigationMethod.Tab);
            box.SelectAll();
        }
        else target.Focus(NavigationMethod.Tab);
        e.Handled = true;
    }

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
    void OnNav(object? s, RoutedEventArgs e) { if (s is Control { Tag: string page }) { Vm.Home.CloseAll.Execute(null); Vm.Go(page); } }

    /// <summary>The prompt over the window: Settings, scrolled to the box that is needed now (Oodle first, then mappings).</summary>
    void OnGoToMappings(object? s, RoutedEventArgs e)
    {
        Vm.Content.CloseSetupPrompt();
        Vm.Home.CloseAll.Execute(null);
        Vm.Go("settings");
        Control box = Vm.Content.OodleMissing ? ReadingBox : MakeMappingsBox;
        // the settings page only lays out once shown
        Avalonia.Threading.Dispatcher.UIThread.Post(() => box.BringIntoView(), Avalonia.Threading.DispatcherPriority.Background);
        _ = FlashAsync(box);
    }

    /// <summary>Outlines a box in red for a few seconds, then fades the outline out.</summary>
    static async Task FlashAsync(Control box)
    {
        box.Classes.Add("flash");
        await Task.Delay(3500);
        box.Classes.Remove("flash");
    }
    void OnHomeTile(object? s, RoutedEventArgs e) { if (s is Control { Tag: string what }) Vm.Home.Open(what); }
    void OnOptionHover(object? s, Avalonia.Input.PointerEventArgs e) { if (s is Control { DataContext: OptionRow row }) Vm.Home.Help = row; }
    void OnLiveryMenu(object? s, RoutedEventArgs e) { if (s is Control { DataContext: CarTile tile }) _ = Vm.Home.LoadLiveryIconsAsync(tile); }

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

    async void OnCarImagePick(object? s, RoutedEventArgs e)
    {
        if (s is not Control { DataContext: CarTile tile }) return;
        if (await PickPicture(L.F("Picture for {0}", tile.Title)) is { } f) await Vm.Home.SetCarImageAsync(tile, f);
    }
    async void OnCarImageReset(object? s, RoutedEventArgs e)
    {
        if (s is Control { DataContext: CarTile tile }) await Vm.Home.SetCarImageAsync(tile, null);
    }
    async void OnLiveryImagePick(object? s, RoutedEventArgs e)
    {
        if (s is not Control { DataContext: LiveryItem item }) return;
        if (await PickPicture(L.F("Picture for {0}", item.Name)) is { } f) await Vm.Home.SetLiveryImageAsync(item, f);
    }
    async void OnLiveryImageReset(object? s, RoutedEventArgs e)
    {
        if (s is Control { DataContext: LiveryItem item }) await Vm.Home.SetLiveryImageAsync(item, null);
    }
    void OnRefresh(object? s, RoutedEventArgs e) => Vm.Refresh();
    void OnRestart(object? s, RoutedEventArgs e) => Vm.RestartLauncher();
    void OnLaunch(object? s, RoutedEventArgs e) => Vm.Launch();
    void OnQuickLaunch(object? s, RoutedEventArgs e) => Vm.QuickStart();
    void OnOpenMods(object? s, RoutedEventArgs e) => Vm.OpenModsFolder();
    void OnReloadContent(object? s, RoutedEventArgs e) => _ = Vm.Content.LoadAsync();
    void OnSaveContentSetup(object? s, RoutedEventArgs e) => Vm.Content.SaveSetup();
    void OnFindContentTools(object? s, RoutedEventArgs e) => Vm.Content.FindAgain();

    /// <summary>A setup slider moved. Only moves the user makes count (pointer or keyboard on it): the slider also
    /// changes its value by itself while its bounds are being bound, and that must never edit a setup.</summary>
    void OnSetupSlider(object? s, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (s is Slider { DataContext: SetupRow row } sl && (sl.IsPointerOver || sl.IsKeyboardFocusWithin || sl.Classes.Contains(":pressed")))
            row.Slide(e.NewValue);
    }

    static readonly FilePickerFileType SetupFiles = new(L.T("ACR setups")) { Patterns = ["*" + AcrLauncher.Core.CarSetupFile.ShareExtension] };

    async void OnExportSetup(object? s, RoutedEventArgs e)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L.T("Export setup"), SuggestedFileName = Vm.Setups.ExportFileName,
            DefaultExtension = AcrLauncher.Core.CarSetupFile.ShareExtension, FileTypeChoices = [SetupFiles],
        });
        if (file?.TryGetLocalPath() is { } path) Vm.Setups.Export(path);
    }

    async void OnImportSetups(object? s, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T("Import setups"), AllowMultiple = true, FileTypeFilter = [SetupFiles],
        });
        Vm.Setups.Import(files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList());
    }
}
