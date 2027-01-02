using Avalonia;
using Avalonia.Controls;

namespace AcrLauncher.App;

/// <summary>Boxes one under the other, in two columns when there is room for both and in one when there isn't. Which boxes
/// go to the second column is fixed (<see cref="SecondFrom"/>), so none changes sides when one of them grows.</summary>
public sealed class SplitColumnsPanel : Panel
{
    /// <summary>The first box of the second column (its place among the children, from 0).</summary>
    public int SecondFrom { get; set; }
    /// <summary>Two columns from this width on.</summary>
    public double TwoFrom { get; set; } = 1200;
    public double ColumnMaxWidth { get; set; } = 760;
    public double Gap { get; set; } = 14;

    (int Columns, double Width) Layout(double width)
    {
        var two = width >= TwoFrom && !double.IsInfinity(width);
        return (two ? 2 : 1, Math.Min(ColumnMaxWidth, two ? (width - Gap) / 2 : width));
    }

    int ColumnOf(int child, int columns) => columns == 2 && child >= SecondFrom ? 1 : 0;

    protected override Size MeasureOverride(Size available)
    {
        var (columns, width) = Layout(available.Width);
        var heights = new double[2];
        for (var i = 0; i < Children.Count; i++)
        {
            Children[i].Measure(new Size(width, double.PositiveInfinity));
            if (!Children[i].IsVisible) continue;
            ref var h = ref heights[ColumnOf(i, columns)];
            h += (h > 0 ? Gap : 0) + Children[i].DesiredSize.Height;
        }
        return new Size(columns * width + (columns - 1) * Gap, Math.Max(heights[0], heights[1]));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (columns, width) = Layout(final.Width);
        var tops = new double[2];
        for (var i = 0; i < Children.Count; i++)
        {
            if (!Children[i].IsVisible) continue;
            var c = ColumnOf(i, columns);
            Children[i].Arrange(new Rect(c * (width + Gap), tops[c], width, Children[i].DesiredSize.Height));
            tops[c] += Children[i].DesiredSize.Height + Gap;
        }
        return final;
    }
}
