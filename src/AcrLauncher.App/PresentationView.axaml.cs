using AcrLauncher.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace AcrLauncher.App;

/// <summary>The Mod presentation page.</summary>
public sealed partial class PresentationView : UserControl
{
    public PresentationView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TopLevel.GetTopLevel(this) is not { } top || DataContext is not PresentationViewModel vm) return;
        (_top = top).AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        vm.SetClip = async s => { if (top.Clipboard is { } c) await c.SetTextAsync(s); };
        vm.Clip = async () => top.Clipboard is { } c ? await c.TryGetTextAsync() : null;
        vm.PickPicture = t => Pick(t, L.T("Pictures"), CustomImages.Extensions);
        vm.PickRoadFile = () => Pick(L.T("Open a road"), L.T("Roads"), MapLinks.FileExtensions);
        (_vm = vm).PropertyChanged += OnVmChanged;

        async Task<string?> Pick(string title, string kind, string[] ext) =>
            (await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title, AllowMultiple = false, FileTypeFilter = [new FilePickerFileType(kind) { Patterns = ext.Select(x => "*" + x).ToList() }],
            })).FirstOrDefault()?.TryGetLocalPath();
    }

    TopLevel? _top;
    PresentationViewModel? _vm;
    void OnVmChanged(object? s, System.ComponentModel.PropertyChangedEventArgs a) { if (a.PropertyName == nameof(PresentationViewModel.Part)) PartScroll.Offset = default; }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _top?.RemoveHandler(KeyDownEvent, OnKey);
        if (_vm != null) _vm.PropertyChanged -= OnVmChanged;
        base.OnDetachedFromVisualTree(e);
    }

    void OnKey(object? s, KeyEventArgs e) { if (e.Key == Key.Escape && DataContext is PresentationViewModel vm && vm.Escape()) e.Handled = true; }

    void OnGuideOutside(object? s, PointerPressedEventArgs e) { if (ReferenceEquals(e.Source, s)) (DataContext as PresentationViewModel)?.CloseGuide.Execute(null); }

    // the map is 800 x 800 inside its Viewbox: positions in it are the map's own pixels
    static readonly Cursor Cross = new(StandardCursorType.Cross);
    PresentationData? Pinning => DataContext is PresentationViewModel { Data: { IsPinning: true } d } ? d : null;
    void OnMapMoved(object? s, PointerEventArgs e)
    {
        var p = e.GetPosition(MapPanel);
        MapPanel.Cursor = Pinning != null ? Cross : null;
        Pinning?.Hover((p.X, p.Y));
    }
    void OnMapLeft(object? s, PointerEventArgs e) => Pinning?.Hover(null);
    void OnMapPressed(object? s, PointerPressedEventArgs e) { var p = e.GetPosition(MapPanel); Pinning?.Click(p.X, p.Y); }

    /// <summary>The list of stage mods is read when it is opened: it looks into every mod's files.</summary>
    void OnModsOpened(object? s, EventArgs e) { if (DataContext is PresentationViewModel { Data: { } d } && d.StageMods.Count == 0) d.ListStageMods.Execute(null); }
}

/// <summary>Two children side by side when there is room (<see cref="From"/>), else one under the other.</summary>
public sealed class SplitPair : Panel
{
    public double Gap { get; set; } = 16;
    public double From { get; set; } = 800;

    bool Wide(double w) => w >= From && !double.IsInfinity(w) && Children.Count == 2;

    protected override Size MeasureOverride(Size a)
    {
        var wide = Wide(a.Width);
        var w = wide ? (a.Width - Gap) / 2 : a.Width;
        double h = 0, most = 0;
        foreach (var c in Children)
        {
            c.Measure(new Size(w, double.PositiveInfinity));
            most = Math.Max(most, c.DesiredSize.Width);
            h = wide ? Math.Max(h, c.DesiredSize.Height) : h + c.DesiredSize.Height + (h > 0 ? Gap : 0);
        }
        return new Size(double.IsInfinity(a.Width) ? most : a.Width, h);
    }

    protected override Size ArrangeOverride(Size f)
    {
        var wide = Wide(f.Width);
        double x = 0, y = 0, w = wide ? (f.Width - Gap) / 2 : f.Width;
        foreach (var c in Children)
        {
            c.Arrange(new Rect(x, y, w, wide ? f.Height : c.DesiredSize.Height));
            if (wide) x += w + Gap; else y += c.DesiredSize.Height + Gap;
        }
        return f;
    }
}
