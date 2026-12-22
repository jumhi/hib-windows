// H.I.B Space (docs/SPACE.md §21): what a device physically looks like, as it travels between the user's own devices.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HIB.Core.Link;
using SkiaSharp;

namespace HIB.Core.Space;

/// <summary>A camera cutout in px of the screen's natural orientation.</summary>
public readonly record struct LookCut(int Left, int Top, int Right, int Bottom);

/// <summary>A phone's or tablet's own screen in its natural orientation. Millimetres and corner are 0 when unknown.</summary>
public sealed record LookScreen(int W, int H, double MmW, double MmH, int Corner, IReadOnlyList<LookCut> Cut);

/// <summary>One of a computer's monitors as it stands. Millimetres are 0 when unknown.</summary>
public sealed record LookMonitor(string Name, int W, int H, double MmW, double MmH, bool BuiltIn, bool Primary);

/// <summary>The <c>look</c> object (§21.1). Anything a device didn't say is null or empty.</summary>
public sealed partial record DeviceLook
{
    /// <summary>§21.3: a larger <c>peerLook</c> is dropped.</summary>
    public const int MaxMessageBytes = 400 * 1024;
    public const int WallMaxBytes = 160 * 1024;
    public const int WallMaxWidth = 1280;
    const int WallMaxSideRead = 4096;
    const int MaxPx = 20_000, MaxMm = 10_000, MaxText = 80, MaxCuts = 8, MaxMonitors = 16;

    static readonly string[] Kinds = { "phone", "foldable", "flip", "tablet", "laptop", "desktop", "allinone", "mini" };

    public string? Kind { get; init; }
    public string? Maker { get; init; }
    public string? Model { get; init; }
    public string? Name { get; init; }
    /// <summary>"#RRGGBB".</summary>
    public string? Color { get; init; }
    public LookScreen? Screen { get; init; }
    public bool Pen { get; init; }
    public IReadOnlyList<LookMonitor> Monitors { get; init; } = Array.Empty<LookMonitor>();
    /// <summary>The wallpaper as a JPEG.</summary>
    public byte[]? Wall { get; init; }

    bool IsEmpty => Kind is null && Maker is null && Model is null && Name is null && Color is null && Screen is null
                    && !Pen && Monitors.Count == 0 && Wall is null;

    /// <summary>Reads a <c>look</c>, leaving out whatever can't be used; null when nothing is left.</summary>
    public static DeviceLook? Parse(JsonElement? look)
    {
        if (look is not { ValueKind: JsonValueKind.Object } d) return null;
        var kind = d.Str("kind");
        var color = d.Str("color");
        var result = new DeviceLook
        {
            Kind = Kinds.Contains(kind) ? kind : null,
            Maker = Text(d, "maker"),
            Model = Text(d, "model"),
            Name = Text(d, "name"),
            Color = color is not null && HexColor().IsMatch(color) ? color.ToUpperInvariant() : null,
            Screen = ParseScreen(d.Obj("screen")),
            Pen = d.Bool("pen") ?? false,
            Monitors = Items(d, "monitors").Take(MaxMonitors).Select(ParseMonitor).OfType<LookMonitor>().ToList(),
            Wall = LenientJson.Base64(d.Str("wall")) is { } wall && IsUsableJpeg(wall) ? wall : null,
        };
        return result.IsEmpty ? null : result;
    }

    public Dictionary<string, object?> ToWire()
    {
        var d = new Dictionary<string, object?>();
        void Put(string key, object? value) { if (value is not null) d[key] = value; }
        Put("kind", Kind);
        Put("maker", Maker);
        Put("model", Model);
        Put("name", Name);
        Put("color", Color);
        if (Screen is { } s)
        {
            var screen = new Dictionary<string, object?> { ["w"] = s.W, ["h"] = s.H };
            PutMm(screen, s.MmW, s.MmH);
            if (s.Corner > 0) screen["corner"] = s.Corner;
            if (s.Cut.Count > 0) screen["cut"] = s.Cut.Select(c => new[] { c.Left, c.Top, c.Right, c.Bottom }).ToArray();
            d["screen"] = screen;
        }
        if (Pen) d["pen"] = true;
        if (Monitors.Count > 0)
        {
            d["monitors"] = Monitors.Select(m =>
            {
                var monitor = new Dictionary<string, object?> { ["name"] = m.Name, ["w"] = m.W, ["h"] = m.H, ["builtin"] = m.BuiltIn, ["primary"] = m.Primary };
                PutMm(monitor, m.MmW, m.MmH);
                return monitor;
            }).ToArray();
        }
        if (Wall is { Length: > 0 }) d["wall"] = Convert.ToBase64String(Wall);
        return d;
    }

    static void PutMm(Dictionary<string, object?> d, double mmW, double mmH)
    {
        if (mmW <= 0 || mmH <= 0) return;
        d["mmW"] = Math.Round(mmW, 1);
        d["mmH"] = Math.Round(mmH, 1);
    }

    static LookScreen? ParseScreen(JsonElement? screen)
    {
        if (screen is not { } d || Size(d) is not { } size) return null;
        var (w, h) = size;
        var (mmW, mmH) = Millimetres(d);
        var cuts = new List<LookCut>();
        foreach (var c in Items(d, "cut").Take(MaxCuts))
        {
            if (c.ValueKind != JsonValueKind.Array || c.GetArrayLength() != 4) continue;
            var v = c.EnumerateArray().Select(n => n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var i) ? i : -1).ToArray();
            if (v[0] >= 0 && v[1] >= 0 && v[2] > v[0] && v[3] > v[1] && v[2] <= w && v[3] <= h) cuts.Add(new LookCut(v[0], v[1], v[2], v[3]));
        }
        var corner = d.Double("corner") is { } r && r > 0 && r <= Math.Min(w, h) / 2.0 ? (int)Math.Round(r) : 0;
        return new LookScreen(w, h, mmW, mmH, corner, cuts);
    }

    static LookMonitor? ParseMonitor(JsonElement d)
    {
        if (Size(d) is not { } size) return null;
        var (mmW, mmH) = Millimetres(d);
        return new LookMonitor(Text(d, "name") ?? "", size.W, size.H, mmW, mmH, d.Bool("builtin") ?? false, d.Bool("primary") ?? false);
    }

    static (int W, int H)? Size(JsonElement d)
        => d.Int("w") is { } w and > 0 and <= MaxPx && d.Int("h") is { } h and > 0 and <= MaxPx ? (w, h) : null;

    static (double W, double H) Millimetres(JsonElement d)
        => d.Double("mmW") is { } w and > 0 and <= MaxMm && d.Double("mmH") is { } h and > 0 and <= MaxMm ? (w, h) : (0, 0);

    static IEnumerable<JsonElement> Items(JsonElement d, string name)
        => d.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : Enumerable.Empty<JsonElement>();

    static string? Text(JsonElement d, string name)
    {
        if (d.Str(name) is not { } s) return null;
        s = new string(s.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return s.Length is > 0 and <= MaxText ? s : null;
    }

    /// <summary>§21.3: a whole JPEG of at most 4096 px a side (decoded small, so a huge one costs nothing).</summary>
    static bool IsUsableJpeg(byte[] bytes)
    {
        try
        {
            using var data = SKData.CreateCopy(bytes);
            using var codec = SKCodec.Create(data);
            if (codec is null || codec.EncodedFormat != SKEncodedImageFormat.Jpeg) return false;
            if (codec.Info.Width is < 1 or > WallMaxSideRead || codec.Info.Height is < 1 or > WallMaxSideRead) return false;
            var small = codec.GetScaledDimensions(0.125f);
            using var bitmap = new SKBitmap(new SKImageInfo(small.Width, small.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
            return codec.GetPixels(bitmap.Info, bitmap.GetPixels()) == SKCodecResult.Success;
        }
        catch { return false; }
    }

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$", RegexOptions.CultureInvariant)]
    private static partial Regex HexColor();
}
