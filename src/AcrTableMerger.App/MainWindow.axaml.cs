using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace AcrTableMerger.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        // back in front: the launcher, or the player by hand, may have changed the mods meanwhile
        Activated += (_, _) => { if (DataContext is MainViewModel vm) _ = vm.RefreshAsync(); };
        // the top bar has a background, so it takes the clicks the system title bar would: move the window here
        TitleBar.PointerPressed += OnTitleBarPressed;
    }

    void OnTitleBarPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.Source is not Visual source) return;
        if (source.FindAncestorOfType<Button>(includeSelf: true) != null) return; // the settings button clicks itself
        if (Within(source, Brand) && DataContext is MainViewModel { SettingsOpen: true } vm)
            vm.SettingsOpen = false; // the logo goes back to the main page
        else if (e.ClickCount == 2)
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        else
            BeginMoveDrag(e);
        e.Handled = true;
    }

    static bool Within(Visual v, Visual ancestor)
    {
        for (Visual? x = v; x != null; x = x.GetVisualParent())
            if (x == ancestor) return true;
        return false;
    }
}
