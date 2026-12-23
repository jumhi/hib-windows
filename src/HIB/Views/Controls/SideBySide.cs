using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;

namespace HIB.Views.Controls;

/// <summary>Two things beside each other (the second takes what's left), or under each other when there's less than <see cref="Least"/>.</summary>
public sealed class SideBySide : Panel
{
    public double Gap { get; set; } = 18;
    public double Least { get; set; } = 460;

    protected override Size MeasureOverride(Size s)
    {
        if (Children.Count < 2) { foreach (var c in Children) c.Measure(s); return Children.Count == 0 ? default : Children[0].DesiredSize; }
        Control a = Children[0], b = Children[1];
        a.Measure(new Size(s.Width, double.PositiveInfinity));
        if (s.Width >= Least)
        {
            b.Measure(new Size(Math.Max(0, s.Width - a.DesiredSize.Width - Gap), double.PositiveInfinity));
            return new Size(a.DesiredSize.Width + Gap + b.DesiredSize.Width, Math.Max(a.DesiredSize.Height, b.DesiredSize.Height));
        }
        b.Measure(new Size(s.Width, double.PositiveInfinity));
        return new Size(Math.Max(a.DesiredSize.Width, b.DesiredSize.Width), a.DesiredSize.Height + Gap + b.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size s)
    {
        if (Children.Count < 2) { foreach (var c in Children) c.Arrange(new Rect(s)); return s; }
        Control a = Children[0], b = Children[1];
        if (s.Width >= Least)
        {
            a.Arrange(new Rect(0, 0, a.DesiredSize.Width, s.Height));
            b.Arrange(new Rect(a.DesiredSize.Width + Gap, 0, Math.Max(0, s.Width - a.DesiredSize.Width - Gap), s.Height));
        }
        else
        {
            a.Arrange(new Rect(0, 0, s.Width, a.DesiredSize.Height));
            b.Arrange(new Rect(0, a.DesiredSize.Height + Gap, s.Width, Math.Max(0, s.Height - a.DesiredSize.Height - Gap)));
        }
        return s;
    }
}
