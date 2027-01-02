using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace AcrLauncher.App;

public partial class PacenotesPage : Page
{
    public PacenotesPage()
    {
        InitializeComponent();
        // the stage picker's locations, stages and variants sit side by side: the wheel scrolls them sideways
        AddHandler(PointerWheelChangedEvent, OnSidewaysWheel, RoutingStrategies.Tunnel);
        // the picked call's words: dragged to change their order (a click still takes one out)
        Chips.AddHandler(PointerPressedEvent, OnChipPressed, RoutingStrategies.Tunnel, true);
        Chips.AddHandler(PointerMovedEvent, OnChipMoved, RoutingStrategies.Tunnel, true);
        Chips.AddHandler(PointerReleasedEvent, OnChipReleased, RoutingStrategies.Tunnel, true);
        Chips.AddHandler(PointerCaptureLostEvent, (_, _) => EndChipDrag(), RoutingStrategies.Bubble, true);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is MainViewModel vm) vm.Pacenotes.ShowBoard();
    }

    /// <summary>A note's menu opened: its name box and its Delete start over.</summary>
    void OnNoteMenu(object? s, EventArgs e)
    {
        OnFlyoutOpened(s, e);
        if (s is Flyout { Content: Control { DataContext: PacenoteEditItem item } }) item.ResetMenu();
    }

    int _dragChip = -1;
    Point _dragStart;
    bool _chipDragging;

    void OnChipPressed(object? s, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(Chips).Properties.IsLeftButtonPressed) return;
        _dragStart = e.GetPosition(Chips);
        _dragChip = ChipAt(_dragStart);
        _chipDragging = false;
    }

    void OnChipMoved(object? s, PointerEventArgs e)
    {
        if (_dragChip < 0) return;
        var p = e.GetPosition(Chips);
        if (!_chipDragging)
        {
            if (Math.Abs(p.X - _dragStart.X) + Math.Abs(p.Y - _dragStart.Y) < 6) return;
            // a drag, not a click: the chip's button lets go, so it takes nothing out
            _chipDragging = true;
            e.Pointer.Capture(Chips);
            Chips.Cursor = new Cursor(StandardCursorType.DragMove);
        }
        // the words move round while dragging, so the new order shows at once
        if (ChipAt(p) is var to and >= 0 && to != _dragChip && Chips.DataContext is PacenotesViewModel vm)
        {
            vm.MoveToken(_dragChip, to);
            _dragChip = to;
        }
        e.Handled = true;
    }

    void OnChipReleased(object? s, PointerReleasedEventArgs e)
    {
        if (_chipDragging) { e.Handled = true; e.Pointer.Capture(null); }
        EndChipDrag();
    }

    void EndChipDrag()
    {
        _dragChip = -1;
        _chipDragging = false;
        Chips.Cursor = null;
    }

    /// <summary>The word chip under a point of the chip list (its margins count), or -1.</summary>
    int ChipAt(Point p)
    {
        for (var i = 0; i < Chips.ItemCount; i++)
            if (Chips.ContainerFromIndex(i) is { } c && c.TranslatePoint(default, Chips) is { } at
                && new Rect(at.X - 3, at.Y - 3, c.Bounds.Width + 6, c.Bounds.Height + 6).Contains(p))
                return i;
        return -1;
    }

    static void OnSidewaysWheel(object? s, PointerWheelEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<ScrollViewer>(true) is not { VerticalScrollBarVisibility: Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } list) return;
        var delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;
        var max = Math.Max(0, list.Extent.Width - list.Viewport.Width);
        if (delta == 0 || max <= 0) return;
        list.Offset = new Vector(Math.Clamp(list.Offset.X - delta * 120, 0, max), list.Offset.Y);
        e.Handled = true;
    }
}
