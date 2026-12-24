// H.I.B Desk without 3D: the same devices as still pictures (Assets/still, made with the same renderer), at the same places. For a
// computer whose graphics can't draw the desk, for the switch in Settings, and while a game has the screen.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using HIB.Desk;

namespace HIB.Views.Desk;

public sealed class StillDesk : Control, IDeskSurface
{
    /// <summary>How much more than the body a picture shows, on each side and at the top, in the body's own units.</summary>
    public const float Rim = 0.35f;
    static readonly Dictionary<string, Still?> Bodies = new();
    readonly Dictionary<DeskPicture, WriteableBitmap> _screens = new(ReferenceEqualityComparer.Instance);
    DeskFrame? _frame;

    public event Action<string>? Failed { add { } remove { } }
    public bool Moves => false;
    public void Show(DeskFrame frame) { _frame = frame; InvalidateVisual(); }

    /// <summary>The picture that shows this body best.</summary>
    public static string NameFor(DeskBody b)
    {
        if (!b.IsMonitor) return b.Model;
        var shape = b.MonitorW / b.MonitorH;
        return shape > 2.8f ? "monitor-superwide" : shape > 2 ? "monitor-wide" : shape < 1 ? "monitor-tall" : "monitor";
    }

    /// <summary>One still picture, and where in it the glass is (left, bottom, right, top), in the body's own units.</summary>
    sealed record Still(Bitmap Picture, float Half, float Tall, float[] Glass);
    static Dictionary<string, float[]>? _sizes;

    static Still? Body(string name)
    {
        if (Bodies.TryGetValue(name, out var had)) return had;
        try
        {
            if (_sizes is null)
            {
                using var r = new System.IO.StreamReader(AssetLoader.Open(new Uri("avares://HIB/Assets/still/sizes.txt")));
                _sizes = r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(' '))
                    .ToDictionary(l => l[0], l => l.Skip(1).Select(n => float.Parse(n, System.Globalization.CultureInfo.InvariantCulture)).ToArray());
            }
            using var s = AssetLoader.Open(new Uri($"avares://HIB/Assets/still/{name}.webp"));
            var at = _sizes[name];
            return Bodies[name] = new Still(new Bitmap(s), at[0], at[1], at[2..]);
        }
        catch { return Bodies[name] = null; }
    }

    IImage Screen(DeskPicture p) => _screens.TryGetValue(p, out var had) ? had : _screens[p] = Paint(p);

    internal static WriteableBitmap Paint(DeskPicture p)
    {
        var b = new WriteableBitmap(new PixelSize(p.W, p.H), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Opaque);
        using (var f = b.Lock())
            for (var y = 0; y < p.H; y++) Marshal.Copy(p.Rgba, y * p.W * 4, f.Address + y * f.RowBytes, p.W * 4);
        return b;
    }

    public override void Render(DrawingContext c)
    {
        var size = Bounds.Size;
        if (size.Width < 2 || size.Height < 2) return;
        c.FillRectangle(Down(("#12174A", 0), ("#0F1C44", 0.4), ("#0B0F2C", 0.62), ("#0A0D25", 1)), new Rect(size));
        if (_frame is not { } frame) return;
        foreach (var p in frame.Pools)
        {
            var m = frame.Camera.Spot(new V3(p.X, 0, p.Z), size);
            var k = frame.Camera.ScaleAt(new V3(p.X, 0, p.Z), size);
            if (p.Dark > 0)
            {
                c.DrawEllipse(new RadialGradientBrush { GradientStops = { new(Color.FromArgb((byte)(200 * p.Dark), 4, 6, 18), 0), new(Color.FromArgb(0, 4, 6, 18), 1) } }, null, m, p.Rx * k * 0.75, p.Rz * k * 0.22);
                continue;
            }
            var color = Color.FromRgb((byte)Math.Min(255, p.Tint.X * 330), (byte)Math.Min(255, p.Tint.Y * 330), (byte)Math.Min(255, p.Tint.Z * 330));
            var brush = new RadialGradientBrush { GradientStops = { new(Color.FromArgb(150, color.R, color.G, color.B), 0), new(Color.FromArgb(0, color.R, color.G, color.B), 1) } };
            c.DrawEllipse(brush, null, m, p.Rx * k * 0.8, p.Rz * k * 0.24);
        }
        foreach (var b in frame.Bodies)
        {
            if (b.Alpha < 0.02) continue;
            Point At(float y) => frame.Camera.Spot(M4.Apply(b.Place, new V3(0, y, 0)), size);
            using var _ = c.PushOpacity(b.Alpha * (b.Light > 0.2 ? 1 : 0.62));
            Draw(c, b.Body, b.Picture, b.Light > 0.2, At(0), Math.Abs(At(0).Y - At(b.Body.Tall).Y) / b.Body.Tall, Screen);
        }
    }

    static LinearGradientBrush Down(params (string Color, double At)[] stops)
    {
        var b = new LinearGradientBrush { StartPoint = new(0, 0, RelativeUnit.Relative), EndPoint = new(0, 1, RelativeUnit.Relative) };
        foreach (var (color, at) in stops) b.GradientStops.Add(new(Color.Parse(color), at));
        return b;
    }

    /// <summary>One device, its feet at a point, <paramref name="k"/> times the body's own units.</summary>
    internal static void Draw(DrawingContext c, DeskBody body, DeskPicture? picture, bool lit, Point feet, double k, Func<DeskPicture, IImage> screen)
    {
        if (Body(NameFor(body)) is not { } still) return;
        // A monitor of another size is the same picture, stretched.
        double v = k * body.Tall / still.Tall, u = k * body.Half / still.Half;
        Rect R(double left, double bottom, double right, double up) => new(feet.X + left * u, feet.Y - up * v, (right - left) * u, (up - bottom) * v);
        if (body.HasGlass)
        {
            var g = still.Glass;
            var glass = R(g[0], g[1], g[2], g[3]);
            var round = body.IsSlab ? glass.Width * 0.09 : 2;
            if (picture is { } pic && lit)
            {
                var (x, y) = DeskRenderer.Cover((float)pic.W / pic.H, (float)(glass.Width / glass.Height));
                var i = screen(pic);
                using (c.PushClip(new RoundedRect(glass, round)))
                    c.DrawImage(i, new Rect(i.Size.Width * (1 - x) / 2, i.Size.Height * (1 - y) / 2, i.Size.Width * x, i.Size.Height * y), glass);
            }
            else c.DrawRectangle(lit ? Down(("#2F6BE6", 0), ("#16306E", 1)) : new SolidColorBrush(Color.Parse("#0B1020")), null, new RoundedRect(glass, round));
        }
        c.DrawImage(still.Picture, R(-still.Half - Rim, -Rim, still.Half + Rim, still.Tall + Rim));
    }

    static readonly Dictionary<string, BodyModel> Models = new();
    /// <summary>The body's shape, read once.</summary>
    public static BodyModel ModelOf(string name)
    {
        if (Models.TryGetValue(name, out var had)) return had;
        using var s = DeskSurfaces.Open(name + ".hib");
        using var m = new System.IO.MemoryStream();
        s.CopyTo(m);
        return Models[name] = BodyModel.Read(m.ToArray());
    }
}
