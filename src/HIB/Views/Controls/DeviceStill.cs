// H.I.B: a device as it stands on the desk, small, wherever a page has to say which device it means (docs/SPACE.md §21, §35.7).
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using HIB.Desk;
using HIB.Views.Desk;

namespace HIB.Views.Controls;

public sealed class DeviceStill : Control
{
    public static readonly StyledProperty<IReadOnlyList<DeskThing>?> ThingsProperty = AvaloniaProperty.Register<DeviceStill, IReadOnlyList<DeskThing>?>(nameof(Things));
    /// <summary>One device, or a few beside each other for "all of them".</summary>
    public IReadOnlyList<DeskThing>? Things { get => GetValue(ThingsProperty); set => SetValue(ThingsProperty, value); }
    static DeviceStill() => AffectsRender<DeviceStill>(ThingsProperty);

    readonly Dictionary<DeskPicture, Bitmap> _screens = new(ReferenceEqualityComparer.Instance);

    IImage Screen(DeskPicture p)
    {
        if (_screens.TryGetValue(p, out var had)) return had;
        if (_screens.Count > 6) _screens.Clear();
        // The desk's own pictures are far larger than this.
        return _screens[p] = StillDesk.Paint(p.Smaller(320));
    }

    /// <summary>How large each is and where its feet are: one fills the room; of a few, none takes more than its share, a little in front of each other.</summary>
    public static (double Scale, double X)[] Fit(IReadOnlyList<(double Half, double Tall)> bodies, Size room)
    {
        if (bodies.Count == 1) return [(Math.Min(room.Width / (2 * bodies[0].Half), room.Height / bodies[0].Tall), room.Width / 2)];
        const double overlap = 0.86;
        var k = bodies.Select((b, i) => Math.Min(room.Width * 0.62 / (2 * b.Half), room.Height * (i == 0 ? 0.95 : 0.8) / b.Tall)).ToArray();
        var wide = bodies.Select((b, i) => 2 * b.Half * k[i] * overlap).Sum();
        var fit = Math.Min(1, room.Width / wide);
        var r = new (double, double)[bodies.Count];
        var at = (room.Width - wide * fit) / 2;
        for (var i = 0; i < r.Length; i++) { var half = bodies[i].Half * k[i] * fit; r[i] = (k[i] * fit, at + half * overlap); at += 2 * half * overlap; }
        return r;
    }

    public override void Render(DrawingContext c)
    {
        if (Things is not { Count: > 0 } things || Bounds.Width < 8 || Bounds.Height < 8) return;
        var fit = Fit(things.Select(t => ((double)t.Body.Half, (double)t.Body.Tall)).ToList(), new Size(Bounds.Width - 6, Bounds.Height - 6));
        // Those further back first: the tallest.
        foreach (var i in Enumerable.Range(0, things.Count).OrderByDescending(i => things[i].Body.Tall))
        {
            var t = things[i];
            var k = fit[i].Scale;
            var feet = new Point(fit[i].X + 3, Bounds.Height - 3);
            c.DrawEllipse(new RadialGradientBrush { GradientStops = { new(Color.FromArgb((byte)(t.On ? 70 : 30), 92, 212, 255), 0), new(Color.FromArgb(0, 92, 212, 255), 1) } }, null, feet, t.Body.Half * k * 1.15, 6);
            StillDesk.Draw(c, t.Body, t.Picture, t.On, feet, k, Screen);
        }
    }
}
