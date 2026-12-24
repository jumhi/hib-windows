// H.I.B Desk: where devices stand when a person puts them there (docs/SPACE.md §32.5): from the shared numbers to this desk and back, two
// that would stand inside each other, and the soft lines that help the hand. Only numbers.
using System;
using System.Collections.Generic;
using System.Linq;
using HIB.Core.Look;

namespace HIB.Desk;

/// <summary>What one body takes up on the floor. Bodies with the same <see cref="Group"/> (a computer's monitors and its case) move together.</summary>
public sealed record DeskSpot(string Group, float X, float Z, float Half = 0.5f, float Deep = 0.5f, bool Placed = false, float Size = 1);

/// <summary>The part of the floor the shared numbers are spread over, as wide and deep as this desk's own arrangement.</summary>
public readonly record struct DeskPlaces(float Wide, float Back, float Front)
{
    public static readonly DeskPlaces Usual = new(4.2f, -2, 3);

    /// <param name="turn">In the room's own way round, in radians.</param>
    public StandAt From(float x, float z, float turn) => new((int)MathF.Round(Math.Clamp(x / Wide, -1, 1) * 1000), (int)MathF.Round(Math.Clamp((z - Back) / (Front - Back), 0, 1) * 1000),
        (int)MathF.Round(Math.Clamp(-turn * 180 / MathF.PI, -60, 60)));
    public (float X, float Z, float Turn) To(StandAt s) => (s.X / 1000f * Wide, Back + s.Z / 1000f * (Front - Back), -s.Turn * MathF.PI / 180);
    public (float X, float Z) Held(float x, float z) => (Math.Clamp(x, -Wide, Wide), Math.Clamp(z, Back, Front));
    /// <summary>Put down somewhere it looks a little to whoever sits in front of the desk.</summary>
    public static float Facing(float x) => Math.Clamp(-x * 4, -24, 24) * MathF.PI / 180;

    /// <summary>
    /// Two inside each other are pushed apart the short way, never past each other; what is still too close after that is drawn a little
    /// smaller. Those that stand by themselves are only moved by one that was put there by hand. This is only drawn, never written down.
    /// </summary>
    public static IReadOnlyList<DeskSpot> Apart(IReadOnlyList<DeskSpot> all)
    {
        if (all.All(s => !s.Placed)) return all;
        var s = all.ToArray();
        static (float X, float Z)? In(DeskSpot a, DeskSpot b)
        {
            float x = (a.Half + b.Half) * 0.94f - MathF.Abs(a.X - b.X), z = (a.Deep + b.Deep) * 0.94f - MathF.Abs(a.Z - b.Z);
            return a.Group != b.Group && x > 0.001f && z > 0.001f ? (x, z) : null;
        }
        void Move(string group, float x, float z) { for (var k = 0; k < s.Length; k++) if (s[k].Group == group) s[k] = s[k] with { X = s[k].X + x, Z = s[k].Z + z }; }
        for (var round = 0; round < 60; round++)
        {
            var moved = false;
            for (var i = 0; i < s.Length; i++)
                for (var j = i + 1; j < s.Length; j++)
                {
                    if (!s[i].Placed && !s[j].Placed || In(s[i], s[j]) is not { } d) continue;
                    moved = true;
                    if (d.Z < d.X * 0.8f)
                    {
                        var way = s[i].Z <= s[j].Z ? -1 : 1;
                        Move(s[i].Group, 0, way * d.Z / 2);
                        Move(s[j].Group, 0, -way * d.Z / 2);
                    }
                    else
                    {
                        var way = s[i].X <= s[j].X ? -1 : 1;
                        Move(s[i].Group, way * d.X / 2, 0);
                        Move(s[j].Group, -way * d.X / 2, 0);
                    }
                }
            if (!moved) return s;
        }
        var tight = s.Where(a => s.Any(b => In(a, b) is not null)).ToHashSet();
        return s.Select(a => tight.Contains(a) ? a with { Size = 0.85f } : a).ToList();
    }

    /// <summary>A line the hand is drawn to: close by it holds, and it lets go gently.</summary>
    public static (float At, float? Line) Magnet(float v, IEnumerable<float> lines, float reach = 0.30f)
    {
        var l = lines.DefaultIfEmpty(float.MaxValue).MinBy(x => MathF.Abs(x - v));
        if (MathF.Abs(l - v) >= reach) return (v, null);
        var far = MathF.Abs(v - l) / reach;
        var k = far < 0.45f ? 0 : (far - 0.45f) / 0.55f;
        return (l + (v - l) * k * k * (3 - 2 * k), far < 0.72f ? l : null);
    }

    /// <summary>The middle, in line with another device, and as far from the middle as another on the other side.</summary>
    public (float X, float Z, float? LineX, float? LineZ) Pulled(float x, float z, IReadOnlyList<(float X, float Z)> others)
    {
        (x, z) = Held(x, z);
        var a = Magnet(x, others.SelectMany(o => new[] { o.X, -o.X }).Append(0));
        var b = Magnet(z, others.Select(o => o.Z));
        return (a.At, b.At, a.Line, b.Line);
    }
}
