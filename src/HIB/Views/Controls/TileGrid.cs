using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;

namespace HIB.Views.Controls;

/// <summary>Tiles of one size, as many beside each other as fit (at least <see cref="Least"/> wide, at most three), all rows equally high.</summary>
public sealed class TileGrid : Panel
{
    public double Gap { get; set; } = 10;
    public double Least { get; set; } = 160;

    int Columns(double width) => Math.Clamp((int)((width + Gap) / (Least + Gap)), 1, Math.Clamp(Children.Count, 1, 3));

    protected override Size MeasureOverride(Size s)
    {
        var width = double.IsFinite(s.Width) ? s.Width : 3 * Least + 2 * Gap;
        var n = Columns(width);
        var w = (width - (n - 1) * Gap) / n;
        foreach (var c in Children) c.Measure(new Size(w, double.PositiveInfinity));
        var high = Children.Count == 0 ? 0 : Children.Max(c => c.DesiredSize.Height);
        var rows = (Children.Count + n - 1) / n;
        return new Size(width, rows == 0 ? 0 : rows * high + (rows - 1) * Gap);
    }

    protected override Size ArrangeOverride(Size s)
    {
        if (Children.Count == 0) return s;
        var n = Columns(s.Width);
        var w = (s.Width - (n - 1) * Gap) / n;
        var high = Children.Max(c => c.DesiredSize.Height);
        for (var i = 0; i < Children.Count; i++) Children[i].Arrange(new Rect(i % n * (w + Gap), i / n * (high + Gap), w, high));
        return s;
    }
}
