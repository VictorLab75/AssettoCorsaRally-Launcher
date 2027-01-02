using AcrLauncher.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;

namespace AcrLauncher.App;

public partial class SetupsPage : Page
{
    public SetupsPage()
    {
        InitializeComponent();
        // what a setting does shows at the right of the boxes, as in the game, or under them in a narrow window
        SetupBody.SizeChanged += (_, e) =>
        {
            PlaceAbout(e.NewSize.Width >= 1000);
            // the title gives way to the buttons beside it
            SetupCarTitle.MaxWidth = Math.Clamp(e.NewSize.Width - 780, 90, 330);
            SetupMeta.IsVisible = e.NewSize.Width >= 1000;
        };
        PlaceAbout(true);
        SetupsViewModel? shown = null;
        void OnTab(object? s, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName == nameof(SetupsViewModel.OpenedTab)) SetupScroll.Offset = default; }
        void Follow(SetupsViewModel? vm) { if (shown != null) shown.PropertyChanged -= OnTab; shown = vm; if (vm != null) vm.PropertyChanged += OnTab; }
        AttachedToVisualTree += (_, _) => Follow((DataContext as MainViewModel)?.Setups);
        DetachedFromVisualTree += (_, _) => Follow(null);
        SetupPanel.PointerExited += (_, _) => { if (DataContext is MainViewModel vm) vm.Setups.Hovered = null; };
        // Tab goes value box → value box, or slider → slider, instead of through every control of a row
        SetupScroll.AddHandler(KeyDownEvent, OnSetupTab, RoutingStrategies.Tunnel);
        SetupScroll.AddHandler(PointerWheelChangedEvent, OnSetupWheel, RoutingStrategies.Tunnel);
    }

    void PlaceAbout(bool beside)
    {
        Grid.SetColumn(SetupAbout, beside ? 1 : 0);
        Grid.SetRow(SetupAbout, beside ? 0 : 1);
        SetupAbout.Width = beside ? 250 : double.NaN;
        SetupAbout.Height = beside ? double.NaN : 104;
        SetupAbout.BorderThickness = beside ? new Thickness(1, 0, 0, 0) : new Thickness(0, 1, 0, 0);
        SetupAbout.Margin = beside ? new Thickness(12, 0, 0, 0) : new Thickness(0, 8, 0, 0);
    }

    void OnSetupSwitch(object? s, RoutedEventArgs e)
    {
        if (s is Control { DataContext: SetupRow row }) row.IsOn = !row.IsOn;
    }

    void OnRowEntered(object? s, PointerEventArgs e) => ShowAbout(s);
    void OnRowFocused(object? s, RoutedEventArgs e) => ShowAbout(s);
    void ShowAbout(object? row)
    {
        if (row is Control { DataContext: SetupRow r }) r.Owner.Hovered = r;
    }

    /// <summary>The wheel scrolls the page, also over a value or a part's box just used (it would change the setting).</summary>
    void OnSetupWheel(object? s, PointerWheelEventArgs e)
    {
        var over = e.Source as Visual;
        var box = e.Source as ComboBox ?? over?.FindAncestorOfType<ComboBox>();
        if (box is not { IsDropDownOpen: false } && over?.FindAncestorOfType<NumericUpDown>(true) == null) return;
        SetupScroll.Offset = SetupScroll.Offset.WithY(Math.Clamp(SetupScroll.Offset.Y - e.Delta.Y * 50, 0,
            Math.Max(0, SetupScroll.Extent.Height - SetupScroll.Viewport.Height)));
        e.Handled = true;
    }

    void OnSetupTab(object? s, KeyEventArgs e)
    {
        if (e.Key != Key.Tab || e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift)) return;
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
        if (focused == null) return;
        // the chain the focused control belongs to: sliders, or the value boxes (typed values and on/off switches)
        var slider = focused as Slider ?? focused.FindAncestorOfType<Slider>();
        Control? current = slider ?? (Control?)(focused as NumericUpDown ?? focused.FindAncestorOfType<NumericUpDown>())
                           ?? (Control?)(focused is Button { DataContext: SetupRow } b && b.Classes.Contains("setupswitch") ? b : null)
                           ?? (Control?)(focused as ComboBox ?? focused.FindAncestorOfType<ComboBox>());
        if (current == null) return;
        var chain = SetupScroll.GetVisualDescendants().OfType<Control>()
            .Where(c => (slider != null ? c is Slider : c is NumericUpDown or ComboBox || c.Classes.Contains("setupswitch")) && c.IsEffectivelyVisible && c.IsEffectivelyEnabled)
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
        var file = await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L.T("Export setup"), SuggestedFileName = Vm.Setups.ExportFileName,
            DefaultExtension = AcrLauncher.Core.CarSetupFile.ShareExtension, FileTypeChoices = [SetupFiles],
        });
        if (file?.TryGetLocalPath() is { } path) Vm.Setups.Export(path);
    }

    async void OnImportSetups(object? s, RoutedEventArgs e)
    {
        var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T("Import setups"), AllowMultiple = true, FileTypeFilter = [SetupFiles],
        });
        Vm.Setups.Import(files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList());
    }
}
