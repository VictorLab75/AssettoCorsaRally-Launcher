using AcrLauncher.Core;
using Avalonia.Markup.Xaml;

namespace AcrTableMerger.App;

/// <summary>The tool's text in its language (the launcher's strings): <c>Text="{vm:T 'Merge tables'}"</c>.</summary>
public sealed class TExtension(string text) : MarkupExtension
{
    public string Text { get; } = text;
    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Text);
}
