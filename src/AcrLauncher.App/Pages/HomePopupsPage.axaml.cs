using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace AcrLauncher.App;

public partial class HomePopupsPage : Page
{
    public HomePopupsPage()
    {
        InitializeComponent();
        // the rally locations, and the stages of one, sit side by side: the wheel scrolls them sideways
        LocationScroll.AddHandler(PointerWheelChangedEvent, OnSidewaysWheel, RoutingStrategies.Tunnel);
        TrackScroll.AddHandler(PointerWheelChangedEvent, OnSidewaysWheel, RoutingStrategies.Tunnel);
    }

    void OnOptionHover(object? s, PointerEventArgs e) { if (s is Control { DataContext: OptionRow row }) Vm.Home.Help = row; }

    void OnSidewaysWheel(object? s, PointerWheelEventArgs e)
    {
        if (s is not ScrollViewer list) return;
        var delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;
        if (delta == 0) return;
        var max = Math.Max(0, list.Extent.Width - list.Viewport.Width);
        list.Offset = new Vector(Math.Clamp(list.Offset.X - delta * 120, 0, max), list.Offset.Y);
        e.Handled = true;
    }
}
