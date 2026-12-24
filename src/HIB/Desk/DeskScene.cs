// H.I.B Desk: what stands where, what moves, and where you look from. Only numbers: no Avalonia controls, no OpenGL. The
// picture, the names and the presses all come from here, so they always agree. Things never cover each other: they stand in one
// row or two, whichever shows them larger in this window.
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using HIB.Core.Look;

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
    /// <summary>What is put somewhere together: a computer with its monitors and its case. A shared monitor is alone.</summary>
    public string Place { get => field ?? Device; init; }
    /// <summary>Where a person put it (§32.5); null: where the desk puts it.</summary>
    public StandAt? At { get; init; }
    /// <summary>What lasts there (§32.6): it plays, its battery is low.</summary>
    public DeskMood Mood { get; init; }
}

public sealed class DeskScene
{
    sealed class Stand
    {
        public required DeskThing Thing;
        public float X, Z, Turn;                 // where it stands
        public float Light, Open, Seen, Rise;     // how far each has come
        public float Lean, Spin, SpinV, Tilt, Hop;
        public bool Held;
        public double Still;                      // since when nobody turned it
        public double Wait;                       // before it comes in
        public float Size = 1;                    // a little smaller where it's crowded
        public float Dx, Dz, Dturn;               // how far it still is from there
        public float Lift;                        // taken up, by a hand or because it was pressed
        public readonly DeskMotion Motion = new();
        public DeskPicture? Came;                 // what just got there
        public float Px => X + Dx;
        public float Pz => Z + Dz;
        public float Pturn => Turn + Dturn;
    }

    sealed record Flight(string From, string To, double Start);

    readonly List<Stand> _stands = new();
    readonly List<Flight> _flights = new();
    double _time, _life, _moved = 1;
    DeskCamera _from = new(new V3(0, 3, 14), new V3(0, 1.4f, 0)), _to = new(new V3(0, 3, 14), new V3(0, 1.4f, 0));
    bool _placed;
    Size _size = new(1100, 720);
    Rect _safe = new(40, 100, 1020, 500);
    string? _at, _hover;
    HashSet<string>? _only;
    bool _first = true;
    string? _lifted, _carried;
    bool _handMade;
    float _edgeFrom = 0.4f, _edgeTo = 0.4f, _nearFrom, _nearTo;
    double _grabX, _grabZ;
    (float? X, float? Z) _lines;

    /// <summary>The user asked the computer for less motion: things are where they belong at once, and nothing moves by itself.</summary>
    public bool Calm { get; set; }
    public IReadOnlyList<DeskThing> Things => _stands.Select(s => s.Thing).ToList();
    public string? At => _at;
    public string? Hovered => _hover;
    public Size Size => _size;
    /// <summary>The floor the devices are put down on, as this window has it.</summary>
    public DeskPlaces Places { get; private set; } = DeskPlaces.Usual;
    /// <summary>Everything can be put somewhere else: the desk is seen from higher up, with all its room.</summary>
    public bool Arranging { get; set { if (field == value) return; field = value; if (!value) Put(); Arrange(true); } }
    /// <summary>A landscape is behind it: where the desk ends is a line you see, and it needs a sky.</summary>
    public bool HasSky { get; set { if (field == value) return; field = value; Arrange(true); } }
    /// <summary>The clock of the landscape, for what lasts; and how much of it is running.</summary>
    public (double Time, float Alive) Moods { get; set; } = (0, 1);
    /// <summary>Where the desk ends (§33.3), in parts of the picture's height from below.</summary>
    public double Edge => _edgeFrom + (_edgeTo - _edgeFrom) * Ease((float)_moved);
    /// <summary>How far the camera has gone up to a device.</summary>
    public double Closeness => _nearFrom + (_nearTo - _nearFrom) * Ease((float)_moved);
    public double Sideways => Math.Clamp(Camera.At.X / Places.Wide, -1, 1);
    /// <summary>True while the camera is on its way.</summary>
    public bool Moving => _moved < 1;
    DeskCamera Camera => Moving ? _from.Toward(_to, Ease((float)_moved)) : _to;
    static float Ease(float t) => t * t * t * (t * (t * 6 - 15) + 10);

    // ---------------- what stands on it ----------------

    public void Set(IReadOnlyList<DeskThing> things)
    {
        var before = _stands.ToDictionary(s => s.Thing.Id);
        var same = things.Count == _stands.Count && things.Zip(_stands).All(p => p.First.Id == p.Second.Thing.Id && p.First.Body == p.Second.Thing.Body && p.First.Order == p.Second.Thing.Order && p.First.At == p.Second.Thing.At && p.First.Place == p.Second.Thing.Place);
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
    /// <param name="how">"forward": the camera goes there. "lift": it comes up from the desk. "still": only its page opens (§32.6).</param>
    public void Go(string? device, Rect safe, IEnumerable<string>? only = null, string how = "forward")
    {
        _lifted = device is not null && how == "lift" ? device : null;
        if (how != "forward") device = null;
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
        float edge = (float)Edge, near = (float)Closeness;
        var stood = _stands.Select(s => (S: s, s.Px, s.Pz, s.Pturn)).ToList();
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
        var byHand = Stood(shown);
        if (byHand || Arranging && _at is null) one = Fit(shown, Arranging ? 24 : Above(shown), _safe, floor: Arranging);
        var last = shown;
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
            last = own;
        }
        (one, var edgeTo) = Sky(one, last);
        (_edgeFrom, _edgeTo) = (smooth ? edge : edgeTo, edgeTo);
        (_nearFrom, _nearTo) = (smooth ? near : _at is null ? 0 : 1, _at is null ? 0 : 1);
        // What was put somewhere goes there; without that a window that changes its size changes at once.
        var glides = smooth && (byHand || _handMade);
        foreach (var (s, x, z, turn) in stood) (s.Dx, s.Dz, s.Dturn) = glides ? (x - s.X, z - s.Z, turn - s.Turn) : (0, 0, 0);
        _handMade = byHand;
        (_from, _to, _moved) = (now, one, smooth ? 0 : 1);
        _placed = true;

        double Smallest(DeskCamera c) => shown.Min(s => c.ScaleAt(new V3(s.X, 1, s.Z), _size));
    }

    /// <summary>Those that were put somewhere go there from their own places, and nobody stands inside another. False: nobody was.</summary>
    bool Stood(List<Stand> shown)
    {
        foreach (var s in shown) s.Size = 1;
        Places = new(MathF.Max(DeskPlaces.Usual.Wide, shown.Max(s => MathF.Abs(s.X))), MathF.Min(DeskPlaces.Usual.Back, shown.Min(s => s.Z) - 0.5f), MathF.Max(DeskPlaces.Usual.Front, shown.Max(s => s.Z) + 0.5f));
        if (shown.All(s => s.Thing.At is null)) return false;
        foreach (var g in shown.GroupBy(s => s.Thing.Place).Where(g => g.First().Thing.At is not null))
        {
            // What belongs together keeps its places beside each other.
            var lead = g.OrderByDescending(s => s.Thing.Hub).ThenByDescending(s => s.Thing.Body.HasGlass).First();
            var (x, z, turn) = Places.To(lead.Thing.At!.Value);
            float dx = x - lead.X, dz = z - lead.Z;
            foreach (var s in g) (s.X, s.Z, s.Turn) = (s.X + dx, s.Z + dz, turn);
        }
        static float Deep(DeskBody b) => b.IsLaptop ? 1.3f : b.IsSlab ? 0.35f : b.IsMonitor ? 0.6f : 0.9f;
        var apart = DeskPlaces.Apart(shown.Select(s => new DeskSpot(s.Thing.Place, s.X, s.Z, s.Thing.Body.Half + 0.15f, Deep(s.Thing.Body), s.Thing.At is not null)).ToList());
        for (var i = 0; i < shown.Count; i++) (shown[i].X, shown[i].Z, shown[i].Size) = (apart[i].X, apart[i].Z, apart[i].Size);
        return true;
    }

    /// <summary>The deeper they stand, the more from above: what's behind is still seen.</summary>
    static float Above(List<Stand> shown) => 9 + 15 * Math.Clamp((shown.Max(s => s.Z) - shown.Min(s => s.Z) - 1) / 4, 0, 1);

    /// <summary>§33.3: the desk ends one unit behind the feet of the one furthest back, with room for a sky above.</summary>
    (DeskCamera Camera, float Edge) Sky(DeskCamera c, List<Stand> shown)
    {
        float End(DeskCamera cam) => 1 - (float)(cam.Spot(new V3(cam.At.X, 0, shown.Min(s => s.Z) - 1), _size).Y / _size.Height);
        var edge = End(c);
        if (HasSky && edge > 0.72f) c = c with { Middle = c.Middle + MathF.Min(0.12f, edge - 0.72f) };
        return (c, Math.Clamp(End(c), 0.40f, 0.72f));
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
    /// <param name="floor">All of the floor has to be seen as well.</param>
    DeskCamera Fit(IReadOnlyList<Stand> stands, float up, Rect room, float lens = 24, bool floor = false)
    {
        var points = stands.SelectMany(s => Corners(s, s.Turn)).ToArray();
        if (floor) points = [.. points, .. new[] { -Places.Wide, Places.Wide }.SelectMany(x => new[] { new V3(x, 0, Places.Back), new V3(x, 0, Places.Front), new V3(x, 1.6f, Places.Back) })];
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

    /// <param name="now">Where it is right now, not where it's going.</param>
    static IEnumerable<V3> Corners(Stand s, float turn, bool now = false)
    {
        var b = s.Thing.Body;
        float back = b.IsLaptop ? -1.5f : -0.45f, near = b.IsSlab ? 0.35f : b.Model == "tower" ? 1.05f : b.IsLaptop ? 1.1f : MathF.Max(0.75f, b.Sag), c = MathF.Cos(turn), n = MathF.Sin(turn);
        foreach (var x in new[] { -b.Half, b.Half })
            foreach (var y in new[] { 0, b.Tall })
                foreach (var z in new[] { back, near })
                    yield return new V3((now ? s.Px : s.X) + (x * c + z * n) * s.Size, y * s.Size, (now ? s.Pz : s.Z) + (-x * n + z * c) * s.Size);
    }

    // ---------------- what the user does ----------------

    public void Hover(string? thing) => _hover = thing;

    IReadOnlyDictionary<string, bool>? _offered;
    /// <summary>Something is in the hand: devices that can take it lean forward a little, the others go dark; null: nothing is.</summary>
    public void Offer(IReadOnlyDictionary<string, bool>? devices) => _offered = devices;
    bool? Offered(Stand s) => _offered is { } o && o.TryGetValue(s.Thing.Device, out var takes) ? takes : null;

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

    /// <summary>Something happened at a device: its body acts (§32.6).</summary>
    /// <param name="came">What got there, for "catch".</param>
    public void Act(string device, string how, DeskPicture? came = null)
    {
        if (Main(device) is not { } s || s.Wait > 0) return;
        if (how == "catch") s.Came = came;
        s.Motion.Act(how, s.Thing.Body.Tall, Calm);
    }

    /// <summary>It comes up from the desk and stays up; null: down again.</summary>
    public void Raise(string? device) => _lifted = device;

    // ---------------- putting it somewhere else ----------------

    /// <summary>The place on the floor under a point of the window; null above where the desk ends.</summary>
    (float X, float Z)? Floor(Point p)
    {
        var c = Camera;
        float wide = (float)(_size.Width / _size.Height), nx = (float)(p.X / _size.Width * 2 - 1), ny = (float)(1 - p.Y / _size.Height * 2);
        var d = c.Ahead + c.Right * ((nx + 1 - 2 * c.Side) * wide * c.Half) + c.Up * ((ny - 1 + 2 * c.Middle) * c.Half);
        if (d.Y > -0.01f) return null;
        var at = c.From + d * (c.From.Y / -d.Y);
        return (at.X, at.Z);
    }

    /// <summary>What's being carried, or null.</summary>
    public string? Carried => _carried;

    /// <summary>A hand takes it; it comes up a little.</summary>
    public bool Take(string thing, Point p)
    {
        if (!Arranging || Find(thing) is not { } s) return false;
        _carried = s.Thing.Place;
        var f = Floor(p) ?? (s.X, s.Z);
        (_grabX, _grabZ) = (s.X - f.X, s.Z - f.Z);
        return true;
    }

    public void Carry(Point p)
    {
        if (_carried is null || Lead(_carried) is not { } s || Floor(p) is not { } f) return;
        MoveTo(s, (float)(f.X + _grabX), (float)(f.Z + _grabZ), true);
    }

    /// <summary>A step with the keyboard.</summary>
    public (string Place, StandAt At)? Shove(string thing, float x, float z)
    {
        if (!Arranging || Find(thing) is not { } any || Lead(any.Thing.Place) is not { } s) return null;
        MoveTo(s, s.X + x, s.Z + z, false);
        return (s.Thing.Place, Places.From(s.X, s.Z, s.Turn));
    }

    void MoveTo(Stand s, float x, float z, bool pulled)
    {
        var (nx, nz) = Places.Held(x, z);
        _lines = default;
        if (pulled)
        {
            var others = _stands.Where(o => o.Thing.Place != s.Thing.Place && Among(o)).GroupBy(o => o.Thing.Place).Select(g => (g.First().X, g.First().Z)).ToList();
            (nx, nz, var lx, var lz) = Places.Pulled(x, z, others);
            _lines = (lx, lz);
        }
        float dx = nx - s.X, dz = nz - s.Z, turn = DeskPlaces.Facing(nx);
        // It follows the hand like something that hangs from it.
        foreach (var o in _stands.Where(o => o.Thing.Place == s.Thing.Place))
        {
            (o.X, o.Z, o.Dx, o.Dz) = (o.X + dx, o.Z + dz, o.Dx - dx, o.Dz - dz);
            (o.Dturn, o.Turn) = (o.Dturn + o.Turn - turn, turn);
        }
    }

    /// <summary>It's let go: where it stands now.</summary>
    public (string Place, StandAt At)? Put()
    {
        if (_carried is not { } place) return null;
        _carried = null;
        _lines = default;
        return Lead(place) is { } s ? (place, Places.From(s.X, s.Z, s.Turn)) : null;
    }

    Stand? Lead(string place) => _stands.Where(s => s.Thing.Place == place).OrderByDescending(s => s.Thing.Hub).ThenByDescending(s => s.Thing.Body.HasGlass).FirstOrDefault();

    /// <summary>Something goes from one device to another.</summary>
    public void Fly(string from, string to) { if (!Calm && from != to && Main(from) is not null && Main(to) is not null && _flights.Count < 6) _flights.Add(new(from, to, _time)); }

    Stand? Find(string thing) => _stands.Find(s => s.Thing.Id == thing);
    Stand? Main(string device) => _stands.Find(s => s.Thing.Device == device);

    // ---------------- time ----------------

    /// <summary>True while something the user should see is moving (its own life not counted).</summary>
    public bool Busy => Moving || _flights.Count > 0 || _stands.Any(s => s.Held || !s.Motion.Still || s.Dx != 0 || s.Dz != 0 || s.Dturn != 0 || s.Lift != LiftOf(s) || s.Hop > 0 || s.Wait > 0 || s.SpinV != 0 || s.Spin != 0 || s.Tilt != 0
        || MathF.Abs(Goal(s).Light - s.Light) > 0.002f || MathF.Abs(Goal(s).Seen - s.Seen) > 0.002f || MathF.Abs(Goal(s).Lean - s.Lean) > 0.002f || MathF.Abs(s.Rise - 1) > 0.002f);

    (float Light, float Seen, float Lean) Goal(Stand s) =>
        (!s.Thing.On ? 0 : Offered(s) == false ? 0.25f : 1, (_at is null ? Among(s) : s.Thing.Device == _at) ? 1 : 0, _hover is not null && _at is null && Find(_hover)?.Thing.Device == s.Thing.Device ? 1 : Offered(s) == true ? 0.45f : 0);

    float LiftOf(Stand s) => s.Thing.Place == _carried ? 0.6f : s.Thing.Device == _lifted ? 1 : 0;

    /// <summary>Lets <paramref name="dt"/> seconds go by.</summary>
    public void Step(double dt)
    {
        dt = Math.Clamp(dt, 0, 0.1);
        _time += dt;
        // It slows down and stops where it is; it never jumps home.
        if (!Calm) _life += dt * Moods.Alive;
        if (Moving) _moved = Math.Min(1, _moved + dt / 0.75);
        _flights.RemoveAll(f => _time - f.Start > 1);
        foreach (var s in _stands)
        {
            var (light, seen, lean) = Goal(s);
            s.Motion.Step((float)dt);
            if (s.Came is not null && s.Motion.Still) s.Came = null;
            if (Calm) (s.Dx, s.Dz, s.Dturn, s.Lift) = (0, 0, 0, LiftOf(s));
            if (Calm) { (s.Light, s.Seen, s.Lean, s.Rise, s.Open, s.Hop, s.Wait) = (light, seen, lean, 1, 1, 0, 0); if (!s.Held && _time - s.Still > 2.5) (s.Spin, s.Tilt, s.SpinV) = (0, 0, 0); continue; }
            if (s.Wait > 0) { s.Wait -= dt; continue; }
            float To(float v, float goal, float speed) { var n = v + (goal - v) * (1 - MathF.Exp(-speed * (float)dt)); return MathF.Abs(goal - n) < 0.0015f ? goal : n; }
            s.Seen = To(s.Seen, seen, 7);
            s.Rise = To(s.Rise, 1, 5);
            s.Open = To(s.Open, 1, 3.2f);
            if (s.Rise > 0.6f) s.Light = To(s.Light, light, 4);
            s.Lean = To(s.Lean, lean, 11);
            var follow = s.Thing.Place == _carried ? 16 : 6;
            (s.Dx, s.Dz, s.Dturn, s.Lift) = (To(s.Dx, 0, follow), To(s.Dz, 0, follow), To(s.Dturn, 0, follow), To(s.Lift, LiftOf(s), 11));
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
        var life = !Calm && s.Thing.Device != _at ? MathF.Sin((float)(_life * Math.Tau / 4.2) + s.X) : 0;
        var hop = s.Hop > 0 ? MathF.Sin(s.Hop * MathF.PI) * 0.22f : 0;
        var y = (s.Thing.Body.IsSlab && s.Thing.On ? 0.05f + 0.035f * life : 0) + hop + s.Lean * 0.09f - (1 - s.Rise) * 0.5f + s.Motion.Up + s.Lift * (0.05f + 0.05f * s.Thing.Body.Tall);
        var m = M4.Mul(M4.Move(s.Px * k, y * k, (s.Pz + 0.35f * s.Lift) * k), M4.TurnY(s.Pturn + s.Spin));
        if (s.Motion.Lean != 0) m = M4.Mul(m, M4.TurnX(s.Motion.Lean));
        if (s.Motion.Roll != 0) m = M4.Mul(m, M4.Mul(M4.Move(0, s.Thing.Body.Tall / 2 * k, 0), M4.Mul(M4.TurnZ(s.Motion.Roll), M4.Move(0, -s.Thing.Body.Tall / 2 * k, 0))));
        if (s.Tilt != 0) m = M4.Mul(m, M4.Mul(M4.Move(0, s.Thing.Body.Tall / 2 * k, 0), M4.Mul(M4.TurnX(s.Tilt), M4.Move(0, -s.Thing.Body.Tall / 2 * k, 0))));
        return M4.Mul(m, M4.Scale(k * s.Size, k * s.Size, k * s.Size));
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
            var fan = !Calm && s.Thing.On ? (float)(_life * Math.Tau / 1.5 % Math.Tau) : 0;
            var shine = s.Light * (DeskMotion.Mood(s.Thing.Mood, Moods.Time, Calm ? 0 : Moods.Alive) + s.Motion.Light);
            bodies.Add(new(b, Place(s, k), shine * (1 + 0.14f * s.Lean), b.IsLaptop ? s.Open * (s.Thing.On ? 1 : 0.86f) : 1, fan, s.Thing.Picture, seen) { Arrived = s.Came, Shows = s.Motion.Arrived });
            var w = b.Half * 2;
            var turn = s.Pturn + s.Spin;
            dark.Add(new(s.Px * k, (s.Pz + 0.05f) * k, (b.IsMonitor ? 1.7f : w * 1.28f) * k, (b.IsLaptop ? 1.35f : b.IsMonitor ? 1 : 1.15f) * k, turn, default, 0.72f * seen));
            var g = (shine * 0.55f + 0.9f * s.Lean) * seen;
            var swell = 1 + s.Motion.Swell;
            if (g < 0.01f) continue;
            var tint = b.IsLaptop ? new V3(0.17f, 0.27f, 0.72f) : b.IsMonitor ? new V3(0.05f, 0.26f, 0.80f) : b.IsSlab ? new V3(0.30f, 0.24f, 0.78f) : new V3(0.06f, 0.42f, 0.70f);
            light.Add(new(s.Px * k, (s.Pz + 1.1f) * k, w * 1.65f * k * swell, 1.9f * k * swell, turn, tint * g, 0));
        }
        return new DeskFrame(cam with { From = cam.From * k, At = cam.At * k }, bodies, [.. dark.Take(8), .. light.Take(8)], Lines(k), Cards(k)) { Pictures = _stands.Select(s => s.Thing.Picture).Concat(_stands.Select(s => s.Came)).OfType<DeskPicture>().Distinct().ToList() };
    }

    /// <summary>A line of light from this PC to every other device that's connected, with something always on its way.</summary>
    List<LightLine> Lines(float k)
    {
        var lines = new List<LightLine>();
        // Where what's in the hand is in line with something.
        if (_lines.X is { } lx) lines.Add(new(lx * k, Places.Back * k, lx * k, 0.5f * k, lx * k, Places.Front * k, 0.5f, 0.8f));
        if (_lines.Z is { } lz) lines.Add(new(-Places.Wide * k, (lz + 0.6f) * k, 0, (lz + 0.6f) * k, Places.Wide * k, (lz + 0.6f) * k, 0.5f, 0.8f));
        if (_stands.Find(s => s.Thing.Hub) is not { } hub) return lines;
        foreach (var s in _stands.Where(s => !s.Thing.Hub && s.Thing.On).GroupBy(s => s.Thing.Device).Select(g => g.First()))
        {
            var seen = MathF.Min(hub.Seen * hub.Light, s.Seen * s.Light);
            if (seen < 0.01f) continue;
            float ax = hub.Px, az = hub.Pz + hub.Thing.Body.Near + 0.2f, bx = s.Px, bz = s.Pz + (s.Thing.Body.IsSlab ? 0.55f : s.Thing.Body.Near + 0.2f);
            var far = MathF.Sqrt((ax - bx) * (ax - bx) + (az - bz) * (az - bz));
            // Between two rows it goes straight down the desk; along one row it swings towards you.
            var mz = MathF.Abs(az - bz) > 3 ? (az + bz) / 2 : MathF.Max(az, bz) + 0.7f + far * 0.09f;
            var phase = !Calm ? (float)(_life / Math.Max(2.2, far * 0.6) % 1) : 0.6f;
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
            var p = V3.Mix(new V3(a.Px, a.Thing.Body.Tall * 0.7f, a.Pz + 0.6f), new V3(b.Px, b.Thing.Body.Tall * 0.6f, b.Pz + 0.6f), t);
            var up = MathF.Sin(t * MathF.PI) * 1.3f;
            cards.Add(new(M4.Mul(M4.Move(p.X * k, (p.Y + up) * k, p.Z * k), M4.Mul(M4.TurnY(t * MathF.Tau), M4.Scale(2 * k, 2 * k, 2 * k))), MathF.Min(1, 8 * MathF.Min(t, 1 - t) + 0.05f)));
        }
        // "note": a blank card of light that comes out of its screen. What the message says is never on it.
        foreach (var s in _stands.Where(s => s.Motion.Note > 0.01f && s.Seen > 0.5f))
        {
            float n = s.Motion.Note, tall = s.Thing.Body.Tall;
            cards.Add(new(M4.Mul(M4.Move((s.Px + MathF.Sin(s.Pturn) * 0.5f) * k, tall * (0.55f + 0.62f * n) * k, (s.Pz + 0.5f) * k), M4.Mul(M4.TurnY(s.Pturn), M4.Scale((0.6f + 0.9f * n) * k, (0.6f + 0.9f * n) * k, k))), Math.Clamp(n * 1.4f, 0, 1)));
        }
        return cards;
    }

    // ---------------- where things are in the window ----------------

    /// <summary>The body as it's seen when the camera has arrived.</summary>
    public Rect Bounds(string thing) => Find(thing) is { } s ? Around(Corners(s, s.Pturn, true).Select(p => Camera.Spot(p, _size))) : default;

    /// <summary>How present it is: names fade with what they name.</summary>
    public double Seen(string thing) => Find(thing) is { } s && s.Wait <= 0 ? s.Seen * s.Rise : 0;

    /// <summary>The middle of the body's top edge: where its name goes.</summary>
    public Point Above(string thing)
    {
        if (Find(thing) is not { } s) return default;
        // A laptop's lid stands at its back edge.
        var back = s.Thing.Body.IsLaptop ? 1.35f : 0;
        return Camera.Spot(new V3(s.Px - MathF.Sin(s.Pturn) * back, s.Thing.Body.Tall * s.Size + s.Lean * 0.09f + s.Lift * (0.05f + 0.05f * s.Thing.Body.Tall), s.Pz - MathF.Cos(s.Pturn) * back), _size);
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
    public bool Faces(string thing) => Find(thing) is { Held: false, Spin: 0, Tilt: 0, Hop: 0, Motion.Still: true, Dx: 0, Dz: 0 };

    /// <summary>The thing under a point of the window, the nearest first.</summary>
    public string? Hit(Point p) => _stands.Where(s => s.Seen > 0.5f && Bounds(s.Thing.Id).Inflate(4).Contains(p)).OrderByDescending(s => s.Z).Select(s => s.Thing.Id).FirstOrDefault();
}
