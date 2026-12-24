// H.I.B Desk: draws the desk with OpenGL ES 3, with the shaders of the phone app (Assets/bodies). It gets a frame and draws
// it, nothing else: what moves, and when to draw, is DeskScene's and DeskView's business.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HIB.Core.Look;
using SkiaSharp;

namespace HIB.Desk;

/// <summary>A picture a screen shows. Kept by identity, so the same one is handed to the graphics chip once.</summary>
public sealed class DeskPicture(int w, int h, byte[] rgba)
{
    public int W => w;
    public int H => h;
    public byte[] Rgba => rgba;

    /// <summary>From a picture file's bytes, at most <paramref name="max"/> wide; null when it isn't one.</summary>
    public static DeskPicture? From(byte[]? file, int max = 1600)
    {
        if (file is null) return null;
        try
        {
            using var b = SKBitmap.Decode(file);
            if (b is null || b.Width < 1 || b.Height < 1) return null;
            var k = Math.Min(1f, (float)max / Math.Max(b.Width, b.Height));
            return Make(Math.Max(1, (int)(b.Width * k)), Math.Max(1, (int)(b.Height * k)),
                (c, r) => { using var i = SKImage.FromBitmap(b); c.DrawImage(i, r, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)); });
        }
        catch { return null; }
    }

    /// <summary>The same, small: for where a device is drawn as large as a thumb.</summary>
    public DeskPicture Smaller(int max)
    {
        if (Math.Max(w, h) <= max) return this;
        var k = (float)max / Math.Max(w, h);
        using var i = SKImage.FromPixelCopy(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque), rgba);
        return Make(Math.Max(1, (int)(w * k)), Math.Max(1, (int)(h * k)), (c, r) => c.DrawImage(i, r, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)));
    }

    public static DeskPicture Make(int w, int h, Action<SKCanvas, SKRect> draw)
    {
        using var s = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var c = new SKCanvas(s)) { c.Clear(SKColors.Black); draw(c, new SKRect(0, 0, w, h)); }
        return new(w, h, s.GetPixelSpan().ToArray());
    }
}

/// <summary>One body in one picture. Everything here is final by the time it is drawn.</summary>
public sealed record BodyDraw(DeskBody Body, float[] Place, float Light, float Open, float Fan, DeskPicture? Picture, float Alpha)
{
    /// <summary>What just got there, and how much of it shows.</summary>
    public DeskPicture? Arrived { get; init; }
    public float Shows { get; init; }
}

/// <summary>A soft light or shadow lying on the desk (a shadow has <paramref name="Dark"/> above 0).</summary>
public readonly record struct Pool(float X, float Z, float Rx, float Rz, float Turn, V3 Tint, float Dark);

/// <summary>A line of light on the desk from one device to another. <paramref name="Phase"/>: where what runs along it is.</summary>
public readonly record struct LightLine(float Ax, float Az, float Mx, float Mz, float Bx, float Bz, float Phase, float Strength);

/// <summary>Something on its way: a small bright card.</summary>
public readonly record struct FlyingCard(float[] Place, float Alpha);

/// <summary>The landscape behind the desk (docs/SPACE.md §33), all it is drawn from. <paramref name="Edge"/>: where the desk ends, in parts of the picture's height.</summary>
/// <param name="Clock">Seconds, to draw it only so often.</param>
public sealed record LandDraw(string Scene, double Hour, double Time, double Air, double Wind, double Edge, double Clock)
{
    public static readonly LandDraw Blue = new(Landscapes.Blue, 12, 0, 0, 0, 0.4, 0);
    /// <summary>The scene that is going, while the new one has come so far.</summary>
    public string? Old { get; init; }
    public double Fade { get; init; } = 1;
    /// <summary>The window in its own points: the land needs no more.</summary>
    public double W { get; init; } = 1280;
    public double H { get; init; } = 800;
    /// <summary>The camera has gone up to a device: 0…1, and which way.</summary>
    public double Near { get; init; }
    public double Side { get; init; }
    /// <summary>The words over it: middle x, y (0…1 from the lower left), half width, half height, in parts of the height.</summary>
    public IReadOnlyList<(float X, float Y, float W, float H)> Names { get; init; } = [];
    /// <summary>It stands still from here: this picture is drawn however new the last one is.</summary>
    public bool Rests { get; init; }
}

/// <summary>A small picture of a landscape to choose it by, drawn on the side.</summary>
public sealed class LandPicture(string scene, double hour, Action<DeskPicture> done)
{
    public const int W = 320, H = 200;
    public string Scene => scene;
    public double Hour => hour;
    public void Done(DeskPicture p) => done(p);
}

public sealed record DeskFrame(DeskCamera Camera, IReadOnlyList<BodyDraw> Bodies, IReadOnlyList<Pool> Pools, IReadOnlyList<LightLine> Lines, IReadOnlyList<FlyingCard> Cards)
{
    public LandDraw Land { get; init; } = LandDraw.Blue;
    /// <summary>Every picture the desk still needs, also of devices that aren't in this frame.</summary>
    public IReadOnlyList<DeskPicture> Pictures { get; init; } = [];
    /// <summary>Nothing moves but the desk's own life: it may be drawn with every dot.</summary>
    public bool Still { get; init; }
    /// <summary>Nothing follows: this picture stays, so it's drawn with every dot.</summary>
    public bool Last { get; init; }
    /// <summary>Only the bodies, nothing behind them.</summary>
    public bool Bare { get; init; }
}

public sealed class DeskRenderer(Gl gl, Func<string, Stream> open, string? header = null) : IDisposable
{
    sealed record Ready(BodyMesh Mesh, int Vao, int Points, int Order);
    sealed record ReadyBody(BodyModel Model, List<(BodyPart Part, List<Ready> Meshes)> Parts);

    const int MostPools = 16, MostNames = 12;
    readonly Dictionary<string, ReadyBody> _bodies = new();
    readonly Dictionary<DeskPicture, int> _pictures = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<string, int> _assets = new();
    readonly Dictionary<(int, string), int> _spots = new();
    int _body, _room, _land, _grain, _line, _card, _paste, _empty, _drawnInto, _color, _depth, _whole, _wholePicture, _w, _h, _samples;

    /// <summary>Builds the shaders. Throws when this graphics driver can't.</summary>
    public void Start()
    {
        string T(string name) { using var r = new StreamReader(open(name), Encoding.UTF8); return Head(r.ReadToEnd()); }
        _body = gl.Program(T("body.vert"), T("body.frag"));
        _room = gl.Program(Head(Landscapes.Text("landscapes-desk.vert")), Head(Landscapes.Text("landscapes-desk.frag")));
        _land = gl.Program(T("room.vert"), Head(Landscapes.Text("landscapes.frag")));
        _line = gl.Program(Head(LineVertex), Head(LineFragment));
        _card = gl.Program(Head(CardVertex), Head(CardFragment));
        _paste = gl.Program(T("room.vert"), Head(PasteFragment));
        _empty = gl.NewVertexArray();
        Asset("studio.png");
        _grain = gl.NewTexture();
        gl.BindTexture(_grain);
        gl.TexImage(256, 256, Landscapes.Grain());
        gl.TexParameter(Gl.MinFilter, Gl.Nearest);
        gl.TexParameter(Gl.MagFilter, Gl.Nearest);
        gl.TexParameter(Gl.WrapS, Gl.Repeat);
        gl.TexParameter(Gl.WrapT, Gl.Repeat);
    }

    string Head(string s) => header is null ? s : s.Replace("#version 300 es", header);

    /// <summary>Draws into framebuffer <paramref name="target"/> of <paramref name="tw"/>×<paramref name="th"/> pixels; the desk itself is drawn at <paramref name="w"/>×<paramref name="h"/> and stretched.</summary>
    public void Draw(DeskFrame frame, int target, int tw, int th, int w, int h)
    {
        gl.ForgetErrors();
        if (!frame.Bare) Lands(frame);
        Room(w, h);
        gl.BindFramebuffer(Gl.Framebuffer, _drawnInto);
        gl.Disable(Gl.ScissorTest);
        gl.Disable(Gl.CullFace);
        gl.Viewport(0, 0, w, h);
        gl.ColorMask(true);
        gl.DepthMask(true);
        gl.ClearColor(0, 0, 0, 0);
        gl.Clear(Gl.ColorBufferBit | Gl.DepthBufferBit);
        var eye = frame.Camera.Matrix((float)w / h);
        if (!frame.Bare)
        {
            DrawRoom(frame, frame.Land.Old ?? frame.Land.Scene, w, h, 1);
            if (frame.Land.Old is not null) DrawRoom(frame, frame.Land.Scene, w, h, (float)frame.Land.Fade);
            DrawLines(frame, eye);
            // What stands on the desk is given back by it.
            gl.UseProgram(_body);
            gl.Enable(Gl.DepthTest);
            gl.DepthFunc(Gl.LEqual);
            gl.Disable(Gl.Blend);
            gl.ColorMask(false);
            foreach (var b in frame.Bodies) DrawBody(b, eye, frame.Camera.From, true, true);
            gl.ColorMask(true);
            gl.Enable(Gl.Blend);
            gl.BlendFunc(Gl.SrcAlpha, Gl.OneMinusSrcAlpha, Gl.Zero, Gl.One);
            foreach (var b in frame.Bodies) DrawBody(b, eye, frame.Camera.From, true, true);
            gl.Clear(Gl.DepthBufferBit);
        }
        gl.UseProgram(_body);
        gl.Enable(Gl.DepthTest);
        gl.DepthFunc(Gl.LEqual);
        gl.Enable(Gl.Blend);
        gl.BlendFunc(Gl.SrcAlpha, Gl.OneMinusSrcAlpha, Gl.One, Gl.OneMinusSrcAlpha);
        foreach (var b in frame.Bodies.OrderBy(b => b.Place[14])) DrawBody(b, eye, frame.Camera.From, false, false);
        DrawCards(frame, eye);
        gl.Disable(Gl.Blend);
        gl.Disable(Gl.DepthTest);
        gl.DepthMask(true);

        // Many samples become one picture, and that goes where it's shown.
        gl.BindFramebuffer(Gl.ReadFramebuffer, _drawnInto);
        gl.BindFramebuffer(Gl.DrawFramebuffer, _whole);
        gl.Blit(w, h);
        gl.BindFramebuffer(Gl.Framebuffer, target);
        gl.Viewport(0, 0, tw, th);
        gl.UseProgram(_paste);
        Texture(_paste, "screen", 0, _wholePicture);
        gl.BindVertexArray(_empty);
        gl.DrawArrays(Gl.Triangles, 3);
        gl.BindVertexArray(0);
        gl.UseProgram(0);
        Forget(frame.Pictures);
        if (gl.Error() is not 0 and var e) throw new DeskGlException(e);
    }

    /// <summary>What draws: the card's name, as its driver says it.</summary>
    public string Card => gl.Text(Gl.Renderer);
    /// <summary>Waits until the picture is really there, to know how long it took.</summary>
    public void Finish() => gl.Finish();

    /// <summary>The last picture, from its top left, four bytes a dot.</summary>
    public byte[] Read()
    {
        gl.BindFramebuffer(Gl.Framebuffer, _whole);
        byte[] up = gl.ReadPixels(_w, _h), b = new byte[up.Length];
        for (var y = 0; y < _h; y++) Buffer.BlockCopy(up, (_h - 1 - y) * _w * 4, b, y * _w * 4, _w * 4);
        return b;
    }

    /// <summary>What it draws into: made again when the size changes.</summary>
    void Room(int w, int h)
    {
        var samples = Math.Min(gl.Integer(Gl.MaxSamples), w * h > 1_700_000 ? 2 : 4);
        if (w == _w && h == _h && samples == _samples) return;
        DropRoom();
        (_w, _h, _samples) = (w, h, samples);
        _color = gl.NewRenderbuffer();
        gl.RenderbufferStorage(_color, samples, Gl.Rgba8, w, h);
        _depth = gl.NewRenderbuffer();
        gl.RenderbufferStorage(_depth, samples, Gl.DepthComponent24, w, h);
        _drawnInto = gl.NewFramebuffer();
        gl.BindFramebuffer(Gl.Framebuffer, _drawnInto);
        gl.FramebufferRenderbuffer(Gl.ColorAttachment0, _color);
        gl.FramebufferRenderbuffer(Gl.DepthAttachment, _depth);
        if (!gl.FramebufferOk()) throw new InvalidOperationException("The desk has nothing to draw into");
        _wholePicture = gl.NewTexture();
        gl.BindTexture(_wholePicture);
        gl.TexImage(w, h, null);
        Smooth(false, false);
        _whole = gl.NewFramebuffer();
        gl.BindFramebuffer(Gl.Framebuffer, _whole);
        gl.FramebufferTexture(_wholePicture);
        if (!gl.FramebufferOk()) throw new InvalidOperationException("The desk has nothing to draw into");
    }

    /// <summary>Nothing to draw for a while: the big working memory (150 MB for a 5120×1440 window) goes back.</summary>
    public void Rest() => DropRoom();

    void DropRoom()
    {
        gl.DeleteFramebuffer(_drawnInto);
        gl.DeleteFramebuffer(_whole);
        gl.DeleteRenderbuffer(_color);
        gl.DeleteRenderbuffer(_depth);
        gl.DeleteTexture(_wholePicture);
        _drawnInto = _whole = _color = _depth = _wholePicture = _w = _h = 0;
    }

    // ---------------- the landscape ----------------

    /// <summary>One landscape, drawn into a picture of its own.</summary>
    sealed class Land { public int Picture, Into, W, H; public LandDraw? Drawn; public string Scene = ""; public double At = double.MinValue; }
    readonly Land[] _lands = [new(), new()];
    readonly Queue<LandPicture> _asked = new();
    int _drawn30;
    /// <summary>How small and how often, for this card.</summary>
    public LandPace Pace { get; } = new();
    /// <summary>It was too slow and is drawn smaller or less often from here on. Worth a line in the log.</summary>
    public event Action<string>? Slowed;

    /// <summary>One small picture with the next frame.</summary>
    public void Ask(LandPicture p) => _asked.Enqueue(p);

    void Lands(DeskFrame frame)
    {
        var l = frame.Land;
        // The one that goes keeps its picture; the new one takes the other.
        if (_lands[0].Scene != l.Scene) (_lands[0], _lands[1]) = (_lands[1], _lands[0]);
        Draw(_lands[0], l.Scene);
        if (l.Old is { } old) Draw(_lands[1], old);
        else if (_lands[1].Picture != 0) Drop(_lands[1]);
        if (_asked.TryDequeue(out var small)) Small(small);

        void Draw(Land into, string scene)
        {
            var (w, h) = Pace.Of(l.W, l.H);
            var had = into.Scene == scene && into.W == w && into.H == h ? into.Drawn : null;
            // Blue has nothing that moves.
            if (had is not null && (scene == Landscapes.Blue || Same(had, l) || !l.Rests && l.Clock > into.At && l.Clock - into.At < 1.0 / Pace.Rate - 0.005)) return;
            if (into.W != w || into.H != h || into.Picture == 0) Make(into, w, h);
            // Waiting for the card costs time itself: only now and then.
            var measure = had is not null && ++_drawn30 % 8 == 0;
            if (measure) gl.Finish();
            var began = System.Diagnostics.Stopwatch.GetTimestamp();
            DrawLand(into, scene, l, (double)w / h);
            (into.Drawn, into.Scene, into.At) = (l, scene, l.Clock);
            if (!measure) return;
            gl.Finish();
            if (Pace.Took(System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds, l.Clock)) Slowed?.Invoke($"the landscape was too slow: {Pace.Size:0.##} of its size, {Pace.Rate} pictures a second");
        }

        static bool Same(LandDraw a, LandDraw b) => a.Time == b.Time && a.Air == b.Air && a.Wind == b.Wind && a.Edge == b.Edge && a.Near == b.Near && a.Side == b.Side && Math.Abs(a.Hour - b.Hour) < 0.0005;
    }

    void Make(Land l, int w, int h)
    {
        Drop(l);
        (l.W, l.H, l.Picture, l.Into) = (w, h, gl.NewTexture(), gl.NewFramebuffer());
        gl.BindTexture(l.Picture);
        gl.TexImage(w, h, null);
        Smooth(false, false);
        gl.BindFramebuffer(Gl.Framebuffer, l.Into);
        gl.FramebufferTexture(l.Picture);
        if (!gl.FramebufferOk()) throw new InvalidOperationException("The landscape has nothing to draw into");
    }

    void Drop(Land l)
    {
        gl.DeleteFramebuffer(l.Into);
        gl.DeleteTexture(l.Picture);
        (l.Picture, l.Into, l.W, l.H, l.Drawn, l.Scene) = (0, 0, 0, 0, null, "");
    }

    /// <param name="cut">How much below isn't wanted, in parts of the whole.</param>
    void DrawLand(Land into, string scene, LandDraw l, double wide, double cut = 0)
    {
        gl.BindFramebuffer(Gl.Framebuffer, into.Into);
        gl.Disable(Gl.ScissorTest);
        gl.Disable(Gl.CullFace);
        gl.Disable(Gl.DepthTest);
        gl.Disable(Gl.Blend);
        gl.ColorMask(true);
        // It is far away: going up to a device brings it 3 % nearer at most, and it hardly moves to the side.
        var k = 1 + 0.03 * l.Near;
        var horizon = Landscapes.Horizon(l.Edge, wide);
        var high = into.H / (1 - cut);
        int vw = (int)Math.Round(into.W * k), vh = (int)Math.Round(high * k);
        gl.Viewport(-(int)Math.Round((vw - into.W) * (0.5 + 0.5 * Math.Clamp(l.Side, -1, 1))), -(int)Math.Round((vh - high) * horizon + high * cut), vw, vh);
        gl.UseProgram(_land);
        var p = _land;
        var light = Landscapes.Light(scene, l.Hour);
        var sun = Landscapes.Sun(scene, l.Hour, wide);
        gl.Uniform(At(p, "scene"), Landscapes.Number(scene));
        gl.Uniform(At(p, "wide"), (float)wide);
        gl.Uniform(At(p, "horizon"), (float)horizon);
        gl.Uniform(At(p, "edge"), (float)l.Edge);
        gl.Uniform(At(p, "dot_"), (float)(1 / high));
        gl.Uniform(At(p, "time"), (float)l.Time);
        gl.Uniform(At(p, "air"), (float)l.Air);
        gl.Uniform(At(p, "wind"), (float)l.Wind);
        gl.Uniform(At(p, "sun"), sun.X, sun.Y, sun.Amount, sun.Moon);
        gl.Uniform(At(p, "stars"), light.Stars);
        gl.Uniform3(At(p, "tone"), light.Tone);
        Texture(p, "grain", 0, _grain);
        gl.BindVertexArray(_empty);
        gl.DrawArrays(Gl.Triangles, 3);
    }

    /// <summary>One to choose by. The desk isn't on it.</summary>
    void Small(LandPicture p)
    {
        var l = new Land();
        Make(l, LandPicture.W, LandPicture.H);
        DrawLand(l, p.Scene, new(p.Scene, p.Hour, 40, 8, 0.45, 0.42, 0), (double)LandPicture.W / LandPicture.H * 0.6, 0.4);
        byte[] up = gl.ReadPixels(l.W, l.H), b = new byte[up.Length];
        for (var y = 0; y < l.H; y++) Buffer.BlockCopy(up, (l.H - 1 - y) * l.W * 4, b, y * l.W * 4, l.W * 4);
        var (w, h) = (l.W, l.H);
        Drop(l);
        p.Done(new DeskPicture(w, h, b));
    }

    /// <param name="seen">Over what is there already: one scene comes while the other goes.</param>
    void DrawRoom(DeskFrame frame, string scene, int w, int h, float seen)
    {
        gl.UseProgram(_room);
        gl.Disable(Gl.DepthTest);
        if (seen >= 1) gl.Disable(Gl.Blend);
        else
        {
            gl.Enable(Gl.Blend);
            gl.BlendAlpha(seen);
            gl.BlendFunc(Gl.ConstantAlpha, Gl.OneMinusConstantAlpha, Gl.Zero, Gl.One);
        }
        var land = frame.Land;
        gl.Uniform(At(_room, "scene"), Landscapes.Number(scene));
        gl.Uniform(At(_room, "wide"), (float)w / h);
        gl.Uniform(At(_room, "edge"), (float)land.Edge);
        gl.Uniform3(At(_room, "tone"), Landscapes.Light(scene, land.Hour).Tone);
        Texture(_room, "land", 0, (_lands[0].Scene == scene ? _lands[0] : _lands[1]).Picture);
        var names = Math.Min(land.Names.Count, MostNames);
        gl.Uniform(At(_room, "names"), names);
        if (names > 0)
        {
            Span<float> at = stackalloc float[names * 4];
            for (var i = 0; i < names; i++) (at[i * 4], at[i * 4 + 1], at[i * 4 + 2], at[i * 4 + 3]) = land.Names[i];
            gl.Uniform4(At(_room, "name"), at);
        }
        var c = frame.Camera;
        var t = c.Half;
        void Put(string name, V3 v) => gl.Uniform(At(_room, name), v.X, v.Y, v.Z);
        Put("eye", c.From);
        Put("ahead", c.Ahead + c.Right * (t * w / h * (1 - 2 * c.Side)));
        Put("right", c.Right * (t * w / h));
        Put("up", c.Up * t);
        gl.Uniform(At(_room, "shift"), 1 - 2 * c.Middle);
        var n = Math.Min(frame.Pools.Count, MostPools);
        gl.Uniform(At(_room, "count"), n);
        if (n > 0)
        {
            Span<float> place = stackalloc float[n * 4], tint = stackalloc float[n * 4], turned = stackalloc float[n * 2];
            for (var i = 0; i < n; i++)
            {
                var p = frame.Pools[i];
                (place[i * 4], place[i * 4 + 1], place[i * 4 + 2], place[i * 4 + 3]) = (p.X, p.Z, p.Rx, p.Rz);
                (tint[i * 4], tint[i * 4 + 1], tint[i * 4 + 2], tint[i * 4 + 3]) = (p.Tint.X, p.Tint.Y, p.Tint.Z, p.Dark);
                (turned[i * 2], turned[i * 2 + 1]) = (MathF.Cos(p.Turn), MathF.Sin(p.Turn));
            }
            gl.Uniform4(At(_room, "place"), place);
            gl.Uniform4(At(_room, "tint"), tint);
            gl.Uniform2(At(_room, "turned"), turned);
        }
        gl.BindVertexArray(_empty);
        gl.DrawArrays(Gl.Triangles, 3);
    }

    void DrawLines(DeskFrame frame, float[] eye)
    {
        if (frame.Lines.Count == 0) return;
        gl.UseProgram(_line);
        gl.Enable(Gl.Blend);
        gl.BlendFunc(Gl.One, Gl.One, Gl.Zero, Gl.One);
        gl.UniformMatrix(At(_line, "eye"), eye);
        gl.BindVertexArray(_empty);
        foreach (var l in frame.Lines)
        {
            gl.Uniform(At(_line, "a"), l.Ax, l.Az);
            gl.Uniform(At(_line, "m"), l.Mx, l.Mz);
            gl.Uniform(At(_line, "b"), l.Bx, l.Bz);
            gl.Uniform(At(_line, "phase"), l.Phase, l.Strength);
            gl.DrawArrays(Gl.TriangleStrip, 98);
        }
    }

    void DrawCards(DeskFrame frame, float[] eye)
    {
        if (frame.Cards.Count == 0) return;
        gl.UseProgram(_card);
        gl.BindVertexArray(_empty);
        foreach (var c in frame.Cards)
        {
            gl.UniformMatrix(At(_card, "eye"), M4.Mul(eye, c.Place));
            gl.Uniform(At(_card, "seen"), c.Alpha);
            gl.DrawArrays(Gl.TriangleStrip, 4);
        }
    }

    void DrawBody(BodyDraw b, float[] eye, V3 from, bool mirror, bool solidOnly)
    {
        if (b.Alpha <= 0.004f || Body(b.Body.Model) is not { } ready) return;
        var p = _body;
        var place = mirror ? M4.Mul(M4.Scale(1, -1, 1), b.Place) : b.Place;
        gl.Uniform(At(p, "from"), from.X, from.Y, from.Z);
        gl.Uniform(At(p, "mirror"), mirror ? 1f : 0f);
        gl.Uniform(At(p, "power"), b.Light);
        gl.Uniform(At(p, "seen"), b.Alpha);
        gl.Uniform(At(p, "sidePaint"), Linear(b.Body.Side.R), Linear(b.Body.Side.G), Linear(b.Body.Side.B));
        gl.Uniform(At(p, "backPaint"), Linear(b.Body.Back.R), Linear(b.Body.Back.G), Linear(b.Body.Back.B));
        var fit = b.Body.Fit(ready.Model);
        gl.Uniform(At(p, "stretch"), fit.Dx, fit.Dy, fit.Bend, fit.On ? 1f : 0f);
        gl.Uniform(At(p, "glass"), fit.Glass[0], fit.Glass[1], fit.Glass[2], fit.Glass[3]);
        Texture(p, "studio", 0, Asset("studio.png"));
        foreach (var (part, meshes) in ready.Parts)
        {
            var own = part.Kind switch
            {
                BodyPartKind.Lid => M4.Mul(part.Pivot, M4.TurnX(1.55f + (ready.Model.Open - 1.55f) * b.Open)),
                BodyPartKind.Fan => M4.Mul(part.Pivot, M4.TurnZ(b.Fan)),
                _ => part.Pivot,
            };
            var world = M4.Mul(place, own);
            gl.UniformMatrix(At(p, "world"), world);
            gl.UniformMatrix(At(p, "eye"), M4.Mul(eye, world));
            foreach (var m in meshes)
            {
                var mesh = m.Mesh;
                if (solidOnly && mesh.Thin) continue;
                var n = mesh.Numbers;
                gl.Uniform(At(p, "type"), (int)mesh.Type);
                gl.Uniform(At(p, "role"), mesh.Role);
                gl.Uniform(At(p, "has"), mesh.Lamp ? 1f : 0f, mesh.Coat ? 1f : 0f);
                gl.Uniform(At(p, "paint"), n[0], n[1], n[2]);
                gl.Uniform(At(p, "stuff"), n[3], n[4], n[5], n[9]);
                gl.Uniform(At(p, "own"), n[6], n[7], n[8]);
                gl.Uniform(At(p, "low"), mesh.Low[0], mesh.Low[1], mesh.Low[2]);
                gl.Uniform(At(p, "size"), mesh.Size[0], mesh.Size[1], mesh.Size[2]);
                switch (mesh.Type)
                {
                    case BodyMeshType.Screen:
                        gl.Uniform(At(p, "shows"), b.Picture is null ? 0f : 1f, 0f);
                        var (x, y) = b.Picture is { } pic ? Cover((float)pic.W / pic.H, fit.Glass[2] / fit.Glass[3]) : (1, 1);
                        gl.Uniform(At(p, "fitA"), x, y);
                        gl.Uniform(At(p, "fitB"), 1f, 1f);
                        Texture(p, "screen", 1, b.Picture is { } shown ? Picture(shown) : Asset("studio.png"));
                        if (b.Arrived is { } came && b.Shows > 0.001f)
                        {
                            gl.Uniform(At(p, "shows"), b.Picture is null ? 0f : 1f, b.Shows);
                            var (cx, cy) = Contain((float)came.W / came.H, fit.Glass[2] / fit.Glass[3]);
                            gl.Uniform(At(p, "fitB"), cx, cy);
                        }
                        Texture(p, "arrived", 2, b.Arrived is { } shows ? Picture(shows) : Asset("studio.png"));
                        break;
                    case BodyMeshType.Keys: Texture(p, "screen", 1, Asset(b.Body.Keys)); break;
                    case BodyMeshType.Holes: Texture(p, "screen", 1, Asset("holes.png")); break;
                }
                gl.DepthMask(!mesh.Thin);
                gl.BindVertexArray(m.Vao);
                gl.DrawElements(mesh.OrderCount);
            }
        }
        gl.DepthMask(true);
    }

    /// <summary>How much of a picture shows so that it fills a screen without being pulled out of shape.</summary>
    public static (float X, float Y) Cover(float picture, float screen) => picture > screen ? (screen / picture, 1) : (1, picture / screen);

    /// <summary>The same the other way: all of the picture is seen, with a little room around it.</summary>
    public static (float X, float Y) Contain(float picture, float screen) => picture > screen ? (1.12f, 1.12f * picture / screen) : (1.12f * screen / picture, 1.12f);

    // ---------------- what the graphics chip holds ----------------

    ReadyBody? Body(string name)
    {
        if (_bodies.TryGetValue(name, out var had)) return had;
        byte[] bytes;
        using (var s = open(name + ".hib")) { using var m = new MemoryStream(); s.CopyTo(m); bytes = m.ToArray(); }
        var model = BodyModel.Read(bytes);
        var parts = model.Parts.Select(part => (part, part.Meshes.Select(m =>
        {
            int vao = gl.NewVertexArray(), points = gl.NewBuffer(), order = gl.NewBuffer();
            gl.BindVertexArray(vao);
            gl.BindBuffer(Gl.ArrayBuffer, points);
            gl.BufferData(Gl.ArrayBuffer, m.Points);
            gl.BindBuffer(Gl.ElementArrayBuffer, order);
            gl.BufferData(Gl.ElementArrayBuffer, m.Order);
            // Four numbers where three would do: Direct3D has no form for three of these.
            gl.Attribute(0, 4, Gl.UnsignedShort, BodyModel.PointBytes, 0);
            gl.Attribute(1, 4, Gl.Byte, BodyModel.PointBytes, 8);
            gl.Attribute(2, 2, Gl.UnsignedShort, BodyModel.PointBytes, 12);
            gl.BindVertexArray(0);
            return new Ready(m, vao, points, order);
        }).ToList())).ToList();
        return _bodies[name] = new ReadyBody(model, parts);
    }

    int Picture(DeskPicture p)
    {
        if (_pictures.TryGetValue(p, out var had)) return had;
        var t = gl.NewTexture();
        gl.BindTexture(t);
        gl.TexImage(p.W, p.H, p.Rgba);
        Smooth(true, false);
        return _pictures[p] = t;
    }

    void Forget(IReadOnlyList<DeskPicture> keep)
    {
        if (_pictures.Count <= keep.Count) return;
        foreach (var gone in _pictures.Keys.Where(p => !keep.Contains(p)).ToList()) { gl.DeleteTexture(_pictures[gone]); _pictures.Remove(gone); }
    }

    /// <summary>A picture that is numbers, not colours: taken as it is, its transparency never mixed in.</summary>
    int Asset(string name)
    {
        if (_assets.TryGetValue(name, out var had)) return had;
        using var s = open(name);
        using var codec = SKCodec.Create(s) ?? throw new InvalidDataException(name);
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var b = new SKBitmap(info);
        codec.GetPixels(info, b.GetPixels());
        var t = gl.NewTexture();
        gl.BindTexture(t);
        gl.TexImage(info.Width, info.Height, b.GetPixelSpan().ToArray());
        var plain = name == "studio.png";
        Smooth(!plain, plain);
        return _assets[name] = t;
    }

    void Smooth(bool small, bool around)
    {
        if (small) gl.GenerateMipmap();
        gl.TexParameter(Gl.MinFilter, small ? Gl.LinearMipmapLinear : Gl.Linear);
        gl.TexParameter(Gl.MagFilter, Gl.Linear);
        gl.TexParameter(Gl.WrapS, around ? Gl.Repeat : Gl.ClampToEdge);
        gl.TexParameter(Gl.WrapT, Gl.ClampToEdge);
    }

    void Texture(int program, string name, int unit, int id)
    {
        gl.ActiveTexture(unit);
        gl.BindTexture(id);
        gl.Uniform(At(program, name), unit);
    }

    int At(int program, string name) => _spots.TryGetValue((program, name), out var at) ? at : _spots[(program, name)] = gl.UniformAt(program, name);

    static float Linear(byte c) { var x = c / 255f; return x <= 0.04045f ? x / 12.92f : MathF.Pow((x + 0.055f) / 1.055f, 2.4f); }

    /// <summary>Gives everything back to the graphics chip.</summary>
    public void Dispose()
    {
        DropRoom();
        foreach (var l in _lands) Drop(l);
        gl.DeleteTexture(_grain);
        foreach (var m in _bodies.Values.SelectMany(b => b.Parts).SelectMany(p => p.Meshes)) { gl.DeleteVertexArray(m.Vao); gl.DeleteBuffer(m.Points); gl.DeleteBuffer(m.Order); }
        foreach (var t in _pictures.Values.Concat(_assets.Values)) gl.DeleteTexture(t);
        gl.DeleteVertexArray(_empty);
        foreach (var p in new[] { _body, _room, _land, _line, _card, _paste }) gl.DeleteProgram(p);
        _bodies.Clear(); _pictures.Clear(); _assets.Clear(); _spots.Clear();
        _body = _room = _land = _grain = _line = _card = _paste = _empty = 0;
    }

    // ---------------- the desk's own: light between the devices, and what flies ----------------

    const string LineVertex = """
        #version 300 es
        uniform mat4 eye; uniform vec2 a, m, b; out vec2 at;
        void main() {
            float k = float(gl_VertexID / 2) / 48.0, s = gl_VertexID % 2 == 0 ? 1.0 : -1.0;
            vec2 p = a * (1.0 - k) * (1.0 - k) + m * 2.0 * k * (1.0 - k) + b * k * k, d = normalize((m - a) * (1.0 - k) + (b - m) * k + vec2(1e-5));
            p += vec2(-d.y, d.x) * 0.055 * s; at = vec2(k, s);
            gl_Position = eye * vec4(p.x, 0.012, p.y, 1.0);
        }
        """;
    const string LineFragment = """
        #version 300 es
        precision highp float; in vec2 at; out vec4 color; uniform vec2 phase;
        void main() {
            float thin = exp(-pow(at.y * 2.5, 2.0)), ends = smoothstep(0.0, 0.10, at.x) * smoothstep(0.0, 0.10, 1.0 - at.x);
            float run = exp(-fract(phase.x - at.x) * 9.0) + 0.5 * exp(-fract(phase.x + 0.5 - at.x) * 14.0);
            vec3 tint = mix(vec3(0.36, 0.83, 1.0), vec3(0.54, 0.48, 1.0), at.x);
            color = vec4(tint * thin * ends * (0.16 + 0.85 * run) * phase.y, 1.0);
        }
        """;
    const string CardVertex = """
        #version 300 es
        uniform mat4 eye; out vec2 at;
        void main() { at = vec2(gl_VertexID % 2 == 0 ? -1.0 : 1.0, gl_VertexID / 2 == 0 ? -1.0 : 1.0); gl_Position = eye * vec4(at.x * 0.17, at.y * 0.22, 0.0, 1.0); }
        """;
    const string CardFragment = """
        #version 300 es
        precision highp float; in vec2 at; out vec4 color; uniform float seen;
        void main() {
            vec2 q = abs(at) * vec2(0.17, 0.22) - vec2(0.13, 0.18); float d = length(max(q, 0.0)) - 0.04;
            color = vec4(mix(vec3(0.45, 0.86, 1.0), vec3(0.72, 0.95, 1.0), at.y * 0.5 + 0.5), seen * (1.0 - smoothstep(-0.004, 0.004, d)));
        }
        """;
    const string PasteFragment = """
        #version 300 es
        precision highp float; in vec2 s; out vec4 color; uniform sampler2D screen;
        void main() { color = texture(screen, s * 0.5 + 0.5); }
        """;
}
