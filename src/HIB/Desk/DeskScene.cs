// H.I.B Desk: what stands where, what moves, and where you look from. Only numbers: no Avalonia controls, no OpenGL. The
// picture, the names and the presses all come from here, so they always agree. Things never cover each other: they stand in one
// row or two, whichever shows them larger in this window.
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;

namespace HIB.Desk;

/// <summary>One body on the desk. A device can have several (this PC's monitors and its case); a shared monitor is its own.</summary>
public sealed record DeskThing(string Id, string Device, DeskBody Body)
{
    public bool On { get; init; }
    /// <summary>Part of the computer H.I.B runs on: the light goes from here.</summary>
    public bool Hub { get; init; }
    /// <summary>Its place from left to right, from Arrange screens; without one it keeps its place in the list.</summary>
    public double? Order { get; init; }
    public DeskPicture? Picture { get; init; }
}

public sealed class DeskScene
{
    sealed class Stand
    {
        public required DeskThing Thing;
        public float X, Z, Turn;                 // where it stands
        public float Light, Open, Seen, Rise;     // how far each has come
        public float Lean, Spin, SpinV, Tilt, TiltV, Hop, Near;
        public bool Held;
        public double Still;                      // since when nobody turned it
        public double Wait;                       // before it comes in
    }

    sealed record Flight(string From, string To, double Start);

    readonly List<Stand> _stands = new();
    readonly List<Flight> _flights = new();
    double _time, _moved = 1;
    DeskCamera _from = new(new V3(0, 3, 14), new V3(0, 1.4f, 0)), _to = new(new V3(0, 3, 14), new V3(0, 1.4f, 0));
    bool _placed;
    Size _size = new(1100, 720);
    Rect _safe = new(40, 100, 1020, 500);
    string? _at, _hover;
    HashSet<string>? _only;
    bool _first = true;

    /// <summary>The user asked the computer for less motion: things are where they belong at once, and nothing moves by itself.</summary>
    public bool Calm { get; set; }
    /// <summary>The desk's own small life: a phone that floats, fans, light on its way.</summary>
    public bool Alive { get; set; } = true;
    public IReadOnlyList<DeskThing> Things => _stands.Select(s => s.Thing).ToList();
    public string? At => _at;
    public string? Hovered => _hover;
    public Size Size => _size;
    /// <summary>True while the camera is on its way.</summary>
    public bool Moving => _moved < 1;
    DeskCamera Camera => Moving ? _from.Toward(_to, Ease((float)_moved)) : _to;
    static float Ease(float t) => t * t * t * (t * (t * 6 - 15) + 10);

    // ---------------- what stands on it ----------------

    public void Set(IReadOnlyList<DeskThing> things)
    {
        var before = _stands.ToDictionary(s => s.Thing.Id);
        var same = things.Count == _stands.Count && things.Zip(_stands).All(p => p.First.Id == p.Second.Thing.Id && p.First.Body == p.Second.Thing.Body && p.First.Order == p.Second.Thing.Order);
        var next = new List<Stand>();
        foreach (var t in things)
        {
            if (before.TryGetValue(t.Id, out var s))
            {
                if (t.On && !s.Thing.On && !Calm) s.Hop = 1; // it's back
                s.Thing = t;
            }
            else s = new Stand { Thing = t, Wait = _first ? 0.12 * next.Count : 0 };
            next.Add(s);
        }
        _stands.Clear();
        _stands.AddRange(next);
        if (_stands.Count > 0) _first = false;
        if (_at is not null && _stands.All(s => s.Thing.Device != _at)) _at = null;
        if (!same) Arrange(before.Count > 0);
    }

    /// <summary>The window, and the part of it the devices may use.</summary>
    public void Room(Size size, Rect safe)
    {
        if (size.Width < 1 || size.Height < 1 || size == _size && safe == _safe) return;
        var resized = size != _size;
        (_size, _safe) = (size, safe);
        Arrange(!resized);
    }

    /// <summary>Goes up to a device (null: back to the whole desk). With <paramref name="only"/>, just these devices stay in sight.</summary>
    public void Go(string? device, Rect safe, IEnumerable<string>? only = null)
    {
        var few = only is null ? null : new HashSet<string>(only);
        if (device is not null && _stands.All(s => s.Thing.Device != device)) device = null;
        if (_at == device && _safe == safe && (few is null ? _only is null : _only?.SetEquals(few) ?? false)) return;
        (_at, _safe, _only) = (device, safe, few);
        Arrange(true);
    }

    /// <summary>How big the names above things are, in points: no device stands so near that a name would touch it or another name.</summary>
    public IReadOnlyDictionary<string, Size>? Names
    {
        get;
        set
        {
            if (value is null ? field is null : field is not null && field.Count == value.Count && value.All(v => field.TryGetValue(v.Key, out var had) && had == v.Value)) return;
            field = value;
            Arrange(true);
        }
    }

    Size NameOf(Stand s) => Names is { } n ? n.TryGetValue(s.Thing.Id, out var size) ? size : default : _stands.Find(o => o.Thing.Device == s.Thing.Device) == s ? new Size(150, 44) : default;

    bool Among(Stand s) => _only is null || _only.Contains(s.Thing.Device);

    void Arrange(bool smooth)
    {
        if (_stands.Count == 0) return;
        smooth &= _placed && !Calm;
        var now = Camera;
        var room = _at is null ? _safe : new Rect(_size);
        var shown = _stands.Where(Among).ToList();
        if (shown.Count == 0) shown = _stands;
        Stand[] back = Row(shown, s => !Front(s)), front = Row(shown, Front);
        // One row with the phone in front of it, or two rows with all small things in front: whichever shows everything larger.
        var one = Settle(back, front, false, room);
        if (back.Length > 0 && front.Length > 0)
        {
            var single = Smallest(one);
            var two = Settle(back, front, true, room);
            one = Smallest(two) < single * 1.08 ? Settle(back, front, false, room) : two;
        }
        if (_at is { } at)
        {
            var own = _stands.Where(s => s.Thing.Device == at).ToList();
            if (own.Count > 1) one = Together(own);
            else
            {
                // A phone leans back by just these degrees, so its glass is seen straight on.
                own[0].Turn = own[0].Thing.Body.IsSlab ? 0 : own[0].Thing.Body.IsLaptop ? 0.24f : 0.1f;
                one = Fit(own, 7.4f, _safe);
            }
        }
        (_from, _to, _moved) = (now, one, smooth ? 0 : 1);
        _placed = true;

        double Smallest(DeskCamera c) => shown.Min(s => c.ScaleAt(new V3(s.X, 1, s.Z), _size));
    }

    /// <summary>
    /// Places everything and finds where to look from. How far apart things must be depends on how large their names are beside them,
    /// and that on how far away the camera is: it goes round a few times until both agree.
    /// </summary>
    DeskCamera Settle(Stand[] back, Stand[] front, bool two, Rect room)
    {
        const float high = 24;
        var all = back.Concat(front).ToList();
        float px = 60, far = 30;
        DeskCamera cam = _to;
        for (var round = 0; round < 7; round++)
        {
            if (two)
            {
                // So far apart that the front ones, with their names, end below the back ones.
                var apart = 0.8f + front.Max(s => s.Thing.Body.Tall + ((float)NameOf(s).Height + 22) / px) / MathF.Tan(high * MathF.PI / 180);
                Line(back, -apart / 2, 0, px, far, room);
                Line(front, apart / 2, 0, px, far, room);
            }
            else Line([.. Around(back, front)], 0, front.Any(s => s.Thing.Body.IsSlab) ? far * 0.2f : 0, px, far, room);
            cam = Fit(all, two ? high : front.Any(s => s.Thing.Body.IsSlab) ? 11 : 8, room);
            px = (px + (float)cam.ScaleAt(new V3(cam.At.X, 1, 0), _size)) / 2;
            var d = cam.From - cam.At;
            far = (far + MathF.Sqrt(d.Dot(d))) / 2;
        }
        // The slots are worked out on the floor. What is really seen (a curved monitor's ends come nearer, a laptop's keys too) has the last word:
        // where two still touch, everything on either side moves apart by just that much.
        for (var round = 0; round < 12; round++)
        {
            var seen = all.Select(s => (S: s, R: Around(Corners(s, s.Turn).Select(p => cam.Spot(p, _size))))).OrderBy(x => x.R.Center.X).ToList();
            var moved = false;
            for (var i = 0; i < seen.Count && !moved; i++)
                for (var j = i + 1; j < seen.Count && !moved; j++)
                {
                    var both = seen[i].R.Intersect(seen[j].R);
                    if (both.Width <= 1 || both.Height <= 1) continue;
                    var by = (float)((both.Width + 6) / cam.ScaleAt(new V3(cam.At.X, 1, MathF.Min(seen[i].S.Z, seen[j].S.Z)), _size)) / 2;
                    for (var k = 0; k < seen.Count; k++) { seen[k].S.X += k <= i ? -by : by; Face(seen[k].S); }
                    moved = true;
                }
            if (!moved) break;
            cam = Fit(all, two ? high : front.Any(s => s.Thing.Body.IsSlab) ? 11 : 8, room);
        }
        return cam;
    }

    /// <summary>What stands at the side looks a little towards the middle.</summary>
    static void Face(Stand s) => s.Turn = Math.Clamp(-s.X * 2.1f, -14, 14) * MathF.PI / 180;

    /// <summary>A computer with its case, up close: turned a little, the case half in front of the monitor's side.</summary>
    DeskCamera Together(List<Stand> own)
    {
        const float turn = -0.30f;
        var row = own.OrderBy(s => s.Thing.Order ?? 0).ToList();
        var x = 0f;
        foreach (var s in row)
        {
            var w = s.Thing.Body.Half * 2;
            if (s.Thing.Body.HasGlass) { (s.X, s.Z) = (x + w / 2, 0); x += w + 0.35f; }
            else (s.X, s.Z) = (x - 0.35f - w * 0.1f, 1.9f);
        }
        float mid = x / 2, c = MathF.Cos(turn), n = MathF.Sin(turn);
        foreach (var s in row) (s.X, s.Z, s.Turn) = ((s.X - mid) * c + s.Z * n, -(s.X - mid) * n + s.Z * c, turn);
        return Fit(own, 7.4f, _safe, 34);
    }

    static bool Front(Stand s) => s.Thing.Body.IsSlab || s.Thing.Body.IsLaptop;

    Stand[] Row(List<Stand> from, Func<Stand, bool> which) => from.Select((s, i) => (s, i)).Where(p => which(p.s))
        .OrderBy(p => p.s.Thing.Order ?? _stands.Where(o => o.Thing.Device == p.s.Thing.Device).Select(o => o.Thing.Order).FirstOrDefault(o => o is not null) ?? double.MaxValue).ThenBy(p => p.i).Select(p => p.s).ToArray();

    /// <summary>The big ones where they really are, laptops beside what they belong to, phones between two computers near the middle.</summary>
    static List<Stand> Around(Stand[] back, Stand[] front)
    {
        var all = back.ToList();
        foreach (var s in front.Where(s => s.Thing.Body.IsLaptop))
        {
            var own = all.FindIndex(o => o.Thing.Device == s.Thing.Device);
            var at = own >= 0 ? own : s.Thing.Order is { } x ? all.FindIndex(o => o.Thing.Order > x) : 0;
            all.Insert(at < 0 ? all.Count : at, s);
        }
        float Width(Stand s) => s.Thing.Body.Half * 2 + 0.8f;
        float half = all.Sum(Width) / 2, gone = 0, best = float.MaxValue;
        var place = all.Count;
        for (var i = 1; i < all.Count; i++)
        {
            gone += Width(all[i - 1]);
            if (all[i - 1].Thing.Device == all[i].Thing.Device || MathF.Abs(gone - half) >= best) continue;
            (best, place) = (MathF.Abs(gone - half), i);
        }
        all.InsertRange(place, front.Where(s => !s.Thing.Body.IsLaptop));
        return all;
    }

    /// <param name="before">How far in front of the row the phones stand.</param>
    void Line(IReadOnlyList<Stand> row, float z, float before, float px, float far, Rect room)
    {
        const float gap = 0.8f;
        float Nearer(float at) => far / MathF.Max(1, far - at);
        // Names never take more than there is.
        var most = room.Width / row.Count(s => NameOf(s).Width > 0) * 0.94;
        float Slot(Stand s)
        {
            var at = s.Thing.Body.IsSlab ? z + before : z;
            var body = (s.Thing.Body.Half * 2 + (s.Thing.Body.IsLaptop ? 1.1f : 0)) * Nearer(at) / Nearer(z) + gap;
            var name = NameOf(s).Width is > 0 and var w ? (float)Math.Min(w + 26, most) / (px * Nearer(z)) : 0;
            return MathF.Max(MathF.Max(body, name), 1.9f);
        }
        var x = -row.Sum(Slot) / 2;
        foreach (var s in row)
        {
            var front = s.Thing.Body.IsSlab ? before : 0;
            // What stands nearer is seen further out: it's put as much further in.
            s.X = (x + Slot(s) / 2) * Nearer(z) / Nearer(z + front);
            s.Z = z + front;
            x += Slot(s);
        }
        foreach (var s in row) Face(s);
    }

    /// <summary>The nearest place from which all of these are inside <paramref name="room"/>.</summary>
    DeskCamera Fit(IReadOnlyList<Stand> stands, float up, Rect room, float lens = 24)
    {
        var points = stands.SelectMany(s => Corners(s, s.Turn)).ToArray();
        var mid = new V3((points.Min(p => p.X) + points.Max(p => p.X)) / 2, points.Max(p => p.Y) / 2, (points.Min(p => p.Z) + points.Max(p => p.Z)) / 2);
        var dir = new V3(0, MathF.Sin(up * MathF.PI / 180), MathF.Cos(up * MathF.PI / 180));
        // A very wide window looks through a longer lens: nothing at its ends is pulled out of shape.
        var fov = MathF.Min(lens, 2 * MathF.Atan(0.55f / (float)(_size.Width / _size.Height)) * 180 / MathF.PI);
        DeskCamera From(float d) => new(mid + dir * d, mid, fov);
        Rect Seen(DeskCamera c) => Around(points.Select(p => c.Spot(p, _size)));
        float near = 4, far = 400;
        for (var i = 0; i < 26; i++)
        {
            var d = (near + far) / 2;
            var r = Seen(From(d));
            if (r.Width <= room.Width && r.Height <= room.Height) far = d; else near = d;
        }
        var cam = From(far);
        for (var i = 0; i < 3; i++)
        {
            var r = Seen(cam);
            cam = cam with { Side = cam.Side + (float)((room.Center.X - r.Center.X) / _size.Width), Middle = cam.Middle + (float)((room.Center.Y - r.Center.Y) / _size.Height) };
        }
        return cam;
    }

    static Rect Around(IEnumerable<Point> points)
    {
        double l = double.MaxValue, t = l, r = -l, b = -l;
        foreach (var p in points) { l = Math.Min(l, p.X); r = Math.Max(r, p.X); t = Math.Min(t, p.Y); b = Math.Max(b, p.Y); }
        return new Rect(l, t, Math.Max(0, r - l), Math.Max(0, b - t));
    }

    static IEnumerable<V3> Corners(Stand s, float turn)
    {
        var b = s.Thing.Body;
        float back = b.IsLaptop ? -1.5f : -0.45f, near = b.IsSlab ? 0.35f : b.Model == "tower" ? 1.05f : b.IsLaptop ? 1.1f : MathF.Max(0.75f, b.Sag), c = MathF.Cos(turn), n = MathF.Sin(turn);
        foreach (var x in new[] { -b.Half, b.Half })
            foreach (var y in new[] { 0, b.Tall })
                foreach (var z in new[] { back, near })
                    yield return new V3(s.X + x * c + z * n, y, s.Z - x * n + z * c);
    }

    // ---------------- what the user does ----------------

    public void Hover(string? thing) => _hover = thing;

    /// <summary>Turns a device by hand: <paramref name="dx"/> and <paramref name="dy"/> are points of the window.</summary>
    public void Spin(string thing, double dx, double dy, double dt)
    {
        if (Find(thing) is not { } s) return;
        s.Held = true;
        s.Spin += (float)dx * 0.011f;
        s.Tilt = Math.Clamp(s.Tilt + (float)dy * 0.004f, -0.35f, 0.35f);
        if (dt > 0.001) s.SpinV = s.SpinV * 0.6f + (float)(dx * 0.011 / dt) * 0.4f;
        s.Still = _time;
    }

    public void LetGo(string thing)
    {
        if (Find(thing) is not { } s) return;
        s.Held = false;
        if (_time - s.Still > 0.12 || Calm) s.SpinV = 0; // it was held still before
        s.SpinV = Math.Clamp(s.SpinV, -14, 14);
        s.Still = _time;
    }

    /// <summary>One quarter of a turn, for the keyboard.</summary>
    public void Nudge(string thing, int way)
    {
        if (Find(thing) is not { } s) return;
        if (Calm) s.Spin += way * MathF.PI / 4; else s.SpinV = way * 3.4f;
        s.Still = _time;
    }

    /// <summary>Something worked: the device gives a small hop.</summary>
    public void Cheer(string device) { if (!Calm) foreach (var s in _stands.Where(s => s.Thing.Device == device)) s.Hop = 1; }

    /// <summary>Something goes from one device to another.</summary>
    public void Fly(string from, string to) { if (!Calm && from != to && Main(from) is not null && Main(to) is not null && _flights.Count < 6) _flights.Add(new(from, to, _time)); }

    Stand? Find(string thing) => _stands.Find(s => s.Thing.Id == thing);
    Stand? Main(string device) => _stands.Find(s => s.Thing.Device == device);

    // ---------------- time ----------------

    /// <summary>True while something the user should see is moving (its own life not counted).</summary>
    public bool Busy => Moving || _flights.Count > 0 || _stands.Any(s => s.Held || s.Hop > 0 || s.Wait > 0 || s.SpinV != 0 || s.Spin != 0 || s.Tilt != 0
        || MathF.Abs(Goal(s).Light - s.Light) > 0.002f || MathF.Abs(Goal(s).Seen - s.Seen) > 0.002f || MathF.Abs(Goal(s).Lean - s.Lean) > 0.002f || MathF.Abs(s.Rise - 1) > 0.002f);

    (float Light, float Seen, float Lean) Goal(Stand s) =>
        (s.Thing.On ? 1 : 0.0f, (_at is null ? Among(s) : s.Thing.Device == _at) ? 1 : 0, _hover is not null && _at is null && Find(_hover)?.Thing.Device == s.Thing.Device ? 1 : 0);

    /// <summary>Lets <paramref name="dt"/> seconds go by.</summary>
    public void Step(double dt)
    {
        dt = Math.Clamp(dt, 0, 0.1);
        _time += dt;
        if (Moving) _moved = Math.Min(1, _moved + dt / 0.75);
        _flights.RemoveAll(f => _time - f.Start > 1);
        foreach (var s in _stands)
        {
            var (light, seen, lean) = Goal(s);
            if (Calm) { (s.Light, s.Seen, s.Lean, s.Rise, s.Open, s.Hop, s.Wait) = (light, seen, lean, 1, 1, 0, 0); if (!s.Held && _time - s.Still > 2.5) (s.Spin, s.Tilt, s.SpinV) = (0, 0, 0); continue; }
            if (s.Wait > 0) { s.Wait -= dt; continue; }
            float To(float v, float goal, float speed) { var n = v + (goal - v) * (1 - MathF.Exp(-speed * (float)dt)); return MathF.Abs(goal - n) < 0.0015f ? goal : n; }
            s.Seen = To(s.Seen, seen, 7);
            s.Rise = To(s.Rise, 1, 5);
            s.Open = To(s.Open, 1, 3.2f);
            if (s.Rise > 0.6f) s.Light = To(s.Light, light, 4);
            s.Lean = To(s.Lean, lean, 11);
            s.Hop = s.Hop > 0 ? MathF.Max(0, s.Hop - (float)dt / 0.55f) : 0;
            if (s.Held) continue;
            if (s.SpinV != 0)
            {
                s.Spin += s.SpinV * (float)dt;
                s.SpinV *= MathF.Exp(-1.9f * (float)dt);
                if (MathF.Abs(s.SpinV) < 0.25f) { s.SpinV = 0; s.Still = _time; }
            }
            else if ((s.Spin != 0 || s.Tilt != 0) && _time - s.Still > 1.4)
            {
                // Home the short way.
                s.Spin = MathF.IEEERemainder(s.Spin, MathF.Tau);
                s.Spin = To(s.Spin, 0, 4);
                s.Tilt = To(s.Tilt, 0, 4);
            }
        }
    }

    // ---------------- the picture ----------------

    float[] Place(Stand s, float k)
    {
        var life = Alive && !Calm && s.Thing.Device != _at ? MathF.Sin((float)(_time * Math.Tau / 4.2) + s.X) : 0;
        var hop = s.Hop > 0 ? MathF.Sin(s.Hop * MathF.PI) * 0.22f : 0;
        var y = (s.Thing.Body.IsSlab && s.Thing.On ? 0.05f + 0.035f * life : 0) + hop + s.Lean * 0.09f - (1 - s.Rise) * 0.5f;
        var m = M4.Mul(M4.Move(s.X * k, y * k, s.Z * k), M4.TurnY(s.Turn + s.Spin));
        if (s.Tilt != 0) m = M4.Mul(m, M4.Mul(M4.Move(0, s.Thing.Body.Tall / 2 * k, 0), M4.Mul(M4.TurnX(s.Tilt), M4.Move(0, -s.Thing.Body.Tall / 2 * k, 0))));
        return M4.Mul(m, M4.Scale(k, k, k));
    }

    public DeskFrame Frame()
    {
        var cam = Camera;
        // The room's light reaches so far: a long row is drawn smaller and nearer instead, which looks the same.
        var far = MathF.Sqrt((cam.From - cam.At).Dot(cam.From - cam.At));
        var k = MathF.Min(1, 14 / far);
        List<BodyDraw> bodies = new();
        List<Pool> dark = new(), light = new();
        foreach (var s in _stands.Where(s => s.Seen > 0.004f && s.Wait <= 0))
        {
            var b = s.Thing.Body;
            var seen = s.Seen * MathF.Min(1, s.Rise * 1.4f);
            var fan = Alive && !Calm && s.Thing.On ? (float)(_time * Math.Tau / 1.5 % Math.Tau) : 0;
            bodies.Add(new(b, Place(s, k), s.Light * (1 + 0.14f * s.Lean), b.IsLaptop ? s.Open * (s.Thing.On ? 1 : 0.86f) : 1, fan, s.Thing.Picture, seen));
            var w = b.Half * 2;
            var turn = s.Turn + s.Spin;
            dark.Add(new(s.X * k, (s.Z + 0.05f) * k, (b.IsMonitor ? 1.7f : w * 1.28f) * k, (b.IsLaptop ? 1.35f : b.IsMonitor ? 1 : 1.15f) * k, turn, default, 0.72f * seen));
            var g = (s.Light * 0.55f + 0.9f * s.Lean) * seen;
            if (g < 0.01f) continue;
            var tint = b.IsLaptop ? new V3(0.17f, 0.27f, 0.72f) : b.IsMonitor ? new V3(0.05f, 0.26f, 0.80f) : b.IsSlab ? new V3(0.30f, 0.24f, 0.78f) : new V3(0.06f, 0.42f, 0.70f);
            light.Add(new(s.X * k, (s.Z + 1.1f) * k, w * 1.65f * k, 1.9f * k, turn, tint * g, 0));
        }
        return new DeskFrame(cam with { From = cam.From * k, At = cam.At * k }, bodies, [.. dark.Take(8), .. light.Take(8)], Lines(k), Cards(k)) { Pictures = _stands.Select(s => s.Thing.Picture).OfType<DeskPicture>().Distinct().ToList() };
    }

    /// <summary>A line of light from this PC to every other device that's connected, with something always on its way.</summary>
    List<LightLine> Lines(float k)
    {
        var lines = new List<LightLine>();
        if (_stands.Find(s => s.Thing.Hub) is not { } hub) return lines;
        foreach (var s in _stands.Where(s => !s.Thing.Hub && s.Thing.On).GroupBy(s => s.Thing.Device).Select(g => g.First()))
        {
            var seen = MathF.Min(hub.Seen * hub.Light, s.Seen * s.Light);
            if (seen < 0.01f) continue;
            float ax = hub.X, az = hub.Z + hub.Thing.Body.Near + 0.2f, bx = s.X, bz = s.Z + (s.Thing.Body.IsSlab ? 0.55f : s.Thing.Body.Near + 0.2f);
            var far = MathF.Sqrt((ax - bx) * (ax - bx) + (az - bz) * (az - bz));
            // Between two rows it goes straight down the desk; along one row it swings towards you.
            var mz = MathF.Abs(az - bz) > 3 ? (az + bz) / 2 : MathF.Max(az, bz) + 0.7f + far * 0.09f;
            var phase = Alive && !Calm ? (float)(_time / Math.Max(2.2, far * 0.6) % 1) : 0.6f;
            lines.Add(new(ax * k, az * k, (MathF.Abs(az - bz) > 3 ? bx : (ax + bx) / 2) * k, mz * k, bx * k, bz * k, phase, seen));
        }
        return lines;
    }

    List<FlyingCard> Cards(float k)
    {
        var cards = new List<FlyingCard>();
        foreach (var f in _flights)
        {
            if (Main(f.From) is not { } a || Main(f.To) is not { } b) continue;
            var t = Ease((float)Math.Clamp(_time - f.Start, 0, 1));
            var p = V3.Mix(new V3(a.X, a.Thing.Body.Tall * 0.7f, a.Z + 0.6f), new V3(b.X, b.Thing.Body.Tall * 0.6f, b.Z + 0.6f), t);
            var up = MathF.Sin(t * MathF.PI) * 1.3f;
            cards.Add(new(M4.Mul(M4.Move(p.X * k, (p.Y + up) * k, p.Z * k), M4.Mul(M4.TurnY(t * MathF.Tau), M4.Scale(2 * k, 2 * k, 2 * k))), MathF.Min(1, 8 * MathF.Min(t, 1 - t) + 0.05f)));
        }
        return cards;
    }

    // ---------------- where things are in the window ----------------

    /// <summary>The body as it's seen when the camera has arrived.</summary>
    public Rect Bounds(string thing) => Find(thing) is { } s ? Around(Corners(s, s.Turn).Select(p => Camera.Spot(p, _size))) : default;

    /// <summary>How present it is: names fade with what they name.</summary>
    public double Seen(string thing) => Find(thing) is { } s && s.Wait <= 0 ? s.Seen * s.Rise : 0;

    /// <summary>The middle of the body's top edge: where its name goes.</summary>
    public Point Above(string thing)
    {
        if (Find(thing) is not { } s) return default;
        // A laptop's lid stands at its back edge.
        var back = s.Thing.Body.IsLaptop ? 1.35f : 0;
        return Camera.Spot(new V3(s.X - MathF.Sin(s.Turn) * back, s.Thing.Body.Tall + s.Lean * 0.09f, s.Z - MathF.Cos(s.Turn) * back), _size);
    }

    /// <summary>The glass of a device that is looked at straight on, for what lies on it.</summary>
    public Rect Glass(string thing, BodyModel model)
    {
        if (Find(thing) is not { } s) return default;
        var g = s.Thing.Body.Fit(model).Glass;
        var m = Place(s, 1);
        V3 P(float x, float y) => M4.Apply(m, new V3(g[0] + x * g[2], g[1] + y * g[3], model.Front - model.Lean * (y + 1) / 2));
        return Around([Camera.Spot(P(-1, -1), _size), Camera.Spot(P(1, 1), _size)]);
    }

    /// <summary>It stands as it was put: nobody is turning it.</summary>
    public bool Faces(string thing) => Find(thing) is { Held: false, Spin: 0, Tilt: 0, Hop: 0 };

    /// <summary>The thing under a point of the window, the nearest first.</summary>
    public string? Hit(Point p) => _stands.Where(s => s.Seen > 0.5f && Bounds(s.Thing.Id).Inflate(4).Contains(p)).OrderByDescending(s => s.Z).Select(s => s.Thing.Id).FirstOrDefault();
}
