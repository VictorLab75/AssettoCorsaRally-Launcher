using AcrLauncher.Core;
using Avalonia.Markup.Xaml;

namespace AcrLauncher.App;

/// <summary>The launcher's text in its language, in XAML: <c>Text="{vm:T 'Search cars'}"</c>; with
/// <c>Short=True</c> its short form where space is tight (<see cref="L.Short"/>).</summary>
public sealed class TExtension(string text) : MarkupExtension
{
    public string Text { get; } = text;
    public bool Short { get; set; }
    public override object ProvideValue(IServiceProvider serviceProvider) => Short ? L.Short(Text) : L.T(Text);
}
