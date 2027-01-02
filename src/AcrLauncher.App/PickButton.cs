using Avalonia.Controls.Primitives;

namespace AcrLauncher.App;

/// <summary>A choice among several (style "seg"): a second click on the one that is on leaves it on.</summary>
public sealed class PickButton : ToggleButton
{
    protected override Type StyleKeyOverride => typeof(ToggleButton);
    protected override void Toggle() { if (IsChecked != true) base.Toggle(); }
}
