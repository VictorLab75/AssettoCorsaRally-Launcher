using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace AcrLauncher.App;

/// <summary>One page of the window (Pages/), bound to the <see cref="MainViewModel"/>.</summary>
public abstract class Page : UserControl
{
    protected MainViewModel Vm => (MainViewModel)DataContext!;
    protected void OnNav(object? s, RoutedEventArgs e) => MainWindow.Current.OnNav(s, e);
    protected void OnFlyoutOpened(object? s, EventArgs e) => MainWindow.Current.OnFlyoutOpened(s, e);
    protected void OnFlyoutChoice(object? s, RoutedEventArgs e) => MainWindow.Current.OnFlyoutChoice(s, e);
    protected void OnOpenMods(object? s, RoutedEventArgs e) => Vm.OpenModsFolder();
}

/// <summary>Where a page goes: it is built the first time it is shown, so the pages never opened cost no memory and no
/// time at the start.</summary>
public sealed class LazyPage : ContentControl
{
    public static readonly StyledProperty<Type?> PageProperty = AvaloniaProperty.Register<LazyPage, Type?>(nameof(Page));
    /// <summary>The page's class.</summary>
    [System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
    public Type? Page { get => GetValue(PageProperty); set => SetValue(PageProperty, value); }

    protected override Type StyleKeyOverride => typeof(ContentControl);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Build();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty) Build();
    }

    /// <summary>The pages not on screen are let go: built again when they are opened (what they show is in their view models).</summary>
    public static void LetGoOfHidden(Visual window)
    {
        foreach (var p in window.GetVisualDescendants().OfType<LazyPage>().Where(p => !p.IsVisible).ToList()) p.Content = null;
    }

    void Build()
    {
        // before the window is up the bindings haven't said yet which page shows
        if (Content == null && IsVisible && Page != null && TopLevel.GetTopLevel(this) != null) Content = Activator.CreateInstance(Page);
    }
}
