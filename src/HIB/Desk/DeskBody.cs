// H.I.B Desk: which body a device gets, from what it says about itself (docs/SPACE.md §21) and, when it doesn't, from its
// model and its screens. The same rules as the Mac (DeviceLook.swift) and the phone app (BodySpec.kt).
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using HIB.Core.Space;

namespace HIB.Desk;

/// <summary>A colour a phone comes in: its name, its back and its frame.</summary>
public sealed record BodyPaint(string Name, Color Back, Color Side);

/// <summary>A body to draw. The millimetres and <see cref="Round"/> (how curved, 0 = flat) are only for a monitor.</summary>
public sealed record DeskBody(string Model, Color Side, Color Back, float MonitorW = 0, float MonitorH = 0, float Round = 0)
{
    const float Unit = 0.0099f, StockW = 540, StockH = 323;
    public static readonly Color Silver = Color.Parse("#C9CACC"), Black = Color.Parse("#1B1D22"), Grey = Color.Parse("#5B5F68");

    /// <summary>Half width and height of each stored body.</summary>
    static readonly Dictionary<string, (float Half, float Tall)> Sizes = new()
    {
        ["mac14"] = (1.438f, 2.013f), ["mac16"] = (1.636f, 2.258f), ["air13"] = (1.399f, 1.933f), ["air15"] = (1.566f, 2.133f),
        ["laptop"] = (1.582f, 2.106f), ["tower"] = (0.516f, 2.282f), ["mini"] = (0.559f, 0.6f), ["studio"] = (0.867f, 0.836f),
        ["phone"] = (0.561f, 2.645f), ["s26"] = (0.538f, 2.484f), ["s26ultra"] = (0.586f, 2.694f), ["tablet"] = (1.037f, 3.450f),
    };
    public static IEnumerable<string> Models => Sizes.Keys.Append("monitor");

    public bool IsMonitor => Model == "monitor";
    public bool IsLaptop => Model is "laptop" || Model.StartsWith("mac") || Model.StartsWith("air");
    /// <summary>A phone or a tablet: on its stand, facing you.</summary>
    public bool IsSlab => Model is "phone" or "s26" or "s26ultra" or "tablet";
    public bool HasGlass => Model is not ("tower" or "mini" or "studio");
    public string Keys => Model == "laptop" ? "keys_pc.png" : "keys_apple.png";
    public float Half => IsMonitor ? MonitorW * Unit / 2 : Sizes[Model].Half;
    /// <summary>How far the ends of a curved screen come forward.</summary>
    public float Sag => IsMonitor && Round > 0 ? Half * Half / (2 * Round * Unit) : 0;
    public float Tall => IsMonitor ? 0.66f + MonitorH * Unit : Sizes[Model].Tall;
    /// <summary>How far it reaches towards you.</summary>
    public float Near => IsLaptop ? 1.25f : 0.9f;

    /// <summary>How the one stored monitor becomes this one: wider, higher, bent; and where its glass then is.</summary>
    public readonly record struct Fitted(bool On, float Dx, float Dy, float Bend, float[] Glass);

    public Fitted Fit(BodyModel m)
    {
        if (!IsMonitor) return new(false, 0, 0, 0, m.Glass);
        float dx = (MonitorW - StockW) * Unit / 2, dy = (MonitorH - StockH) * Unit;
        float bottom = m.Glass[1] - m.Glass[3], top = m.Glass[1] + m.Glass[3] + dy;
        return new(true, dx, dy, Round > 0 ? 1 / (Round * Unit) : 0, [m.Glass[0], (top + bottom) / 2, m.Glass[2] + dx, (top - bottom) / 2]);
    }

    // ---------------- phones and tablets ----------------

    static BodyPaint P(string name, string back, string side) => new(name, Color.Parse(back), Color.Parse(side));
    static readonly BodyPaint[] S26 =
    [
        P("Cobalt Violet", "#5E5E7A", "#6A6A86"), P("Sky Blue", "#CFDDE8", "#B9C9D6"), P("Black", "#33363B", "#3A3D43"),
        P("White", "#F4F5F7", "#C9CBD0"), P("Silver Shadow", "#9E9FA1", "#A6A7AA"), P("Pink Gold", "#EFDED4", "#DCC4B6"),
    ];
    static readonly BodyPaint[] Plain =
    [
        P("Graphite", "#4A4D55", "#5C6068"), P("Black", "#1C1D21", "#2A2B30"), P("White", "#F1F2F4", "#C9CBD0"),
        P("Silver", "#B9BCC2", "#A6A9AF"), P("Blue", "#5B7BA8", "#5A7299"), P("Green", "#6E8B74", "#6A8570"),
    ];

    static string PhoneModel(DeviceLook? look, string model, string name)
    {
        var m = (look?.Model ?? model).ToUpperInvariant();
        var all = $"{m} {look?.Name} {name}".ToLowerInvariant();
        if (look?.Kind == "tablet" || all.Contains(" tab ") || all.Contains("tablet")) return "tablet";
        if (m.StartsWith("SM-S948") || all.Contains("s26 ultra")) return "s26ultra";
        return m.StartsWith("SM-S94") || all.Contains("s26") ? "s26" : "phone";
    }

    /// <summary>The colours to choose from: a phone can't tell its own.</summary>
    public static IReadOnlyList<BodyPaint> Paints(DeviceLook? look, string model = "", string name = "")
    {
        var list = PhoneModel(look, model, name).StartsWith("s26") ? S26 : Plain;
        return look?.Color is { } c && Color.TryParse(c, out var own) ? list.Prepend(new BodyPaint("Its own", own, own)).ToList() : list;
    }

    public static DeskBody Phone(DeviceLook? look, string model, string name, int paint = 0)
    {
        var paints = Paints(look, model, name);
        var p = paints[Math.Clamp(paint, 0, paints.Count - 1)];
        return new(PhoneModel(look, model, name), p.Side, p.Back);
    }

    // ---------------- computers ----------------

    static readonly HashSet<string> Big = ["MacBookPro18,1", "MacBookPro18,2", "Mac14,6", "Mac14,10", "Mac15,7", "Mac15,9", "Mac15,11", "Mac16,5", "Mac16,7", "Mac17,6", "Mac17,8"];
    static readonly HashSet<string> Air = ["Mac14,2", "Mac15,12", "Mac16,12"], Air15 = ["Mac14,15", "Mac15,13", "Mac16,13"];
    static readonly HashSet<string> Studio = ["Mac13,1", "Mac13,2", "Mac14,13", "Mac14,14", "Mac15,14", "Mac16,9"], Mini = ["Mac14,3", "Mac14,12", "Mac16,10", "Mac16,11", "Macmini9,1"];
    static readonly HashSet<string> IMac = ["Mac15,4", "Mac15,5", "Mac16,2", "Mac16,3"];

    /// <summary>The computer itself, without the monitors beside it.</summary>
    public static DeskBody Computer(DeviceLook? look, bool mac, string type = "")
    {
        var m = look?.Model ?? "";
        var all = $"{m} {look?.Name} {type}".ToLowerInvariant();
        var own = look?.Color is { } c && Color.TryParse(c, out var x) ? x : (Color?)null;
        DeskBody B(string model, Color d) => new(model, own ?? d, own ?? d);
        if (mac)
        {
            if (look?.Kind == "allinone" || IMac.Contains(m) || all.Contains("imac")) return new("monitor", own ?? Silver, own ?? Silver, 547, 360);
            if (Studio.Contains(m) || all.Contains("studio")) return B("studio", Silver);
            if (look?.Kind == "mini" || Mini.Contains(m) || all.Contains("mini")) return B("mini", Silver);
            if (look?.Kind == "desktop" || all.Replace(" ", "").Contains("macpro")) return B("tower", Silver);
            return B(Big.Contains(m) ? "mac16" : Air15.Contains(m) ? "air15" : Air.Contains(m) || all.Contains("air") ? "air13" : "mac14", Silver);
        }
        if (look?.Kind is "laptop" or "tablet" || look?.Kind is null && ((look?.Monitors.Any(x => x.BuiltIn) ?? false) || all.Contains("laptop") || all.Contains("notebook"))) return B("laptop", Grey);
        if (look?.Kind == "allinone") return Monitor(look.Monitors.FirstOrDefault(x => x.BuiltIn) ?? look.Monitors.FirstOrDefault());
        return look?.Kind == "mini" ? B("mini", Black) : new("tower", Black, Black);
    }

    /// <summary>A monitor in its real size and curve; what it doesn't say is filled in from its shape.</summary>
    public static DeskBody Monitor(LookMonitor? m)
    {
        if (m is null) return new("monitor", Black, Black, StockW, StockH);
        var shape = m.H > 0 && m.W > 0 ? (float)m.W / m.H : 16 / 9f;
        var n = m.Name.ToLowerInvariant();
        bool g9 = n.Contains("g9") || n.Contains("g95") || n.Contains("g93"), oled = n.Contains("oled");
        float w = StockW, h = w / shape + 16;
        if (m.MmW is > 250 and < 1400 && m.MmH > 150) (w, h) = ((float)m.MmW + 9, (float)m.MmH + 20);
        else if (shape > 2.2f) { w = shape > 3 ? 1196 : 800; h = w / shape + 16; }
        else if (shape < 1) { w = 310; h = w / shape + 16; }
        var round = shape > 2.2f ? (g9 && !oled ? 1000 : shape > 3 ? 1800 : 1500) : 0;
        var paint = g9 && oled ? Color.Parse("#C6C8CD") : Black;
        return new("monitor", paint, paint, Math.Clamp(w, 260, 1400), Math.Clamp(h, 170, 800), round);
    }
}
