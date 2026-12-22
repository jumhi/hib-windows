// H.I.B Desk: the little bit of 3D the desk needs, the same as in the phone app (DeskMath.kt). Matrices are column by column,
// as OpenGL wants them. Names and presses use the same numbers as the picture, so they can't be somewhere else.
using System;
using Avalonia;

namespace HIB.Desk;

public readonly record struct V3(float X, float Y, float Z)
{
    public static V3 operator +(V3 a, V3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static V3 operator -(V3 a, V3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static V3 operator *(V3 a, float k) => new(a.X * k, a.Y * k, a.Z * k);
    public float Dot(V3 o) => X * o.X + Y * o.Y + Z * o.Z;
    public V3 Cross(V3 o) => new(Y * o.Z - Z * o.Y, Z * o.X - X * o.Z, X * o.Y - Y * o.X);
    public V3 Unit() { var l = MathF.Sqrt(Dot(this)); return l > 1e-6f ? this * (1 / l) : this; }
    public static V3 Mix(V3 a, V3 b, float t) => a + (b - a) * t;
}

public static class M4
{
    public static float[] One() { var o = new float[16]; o[0] = o[5] = o[10] = o[15] = 1; return o; }

    public static float[] Mul(float[] a, float[] b)
    {
        var o = new float[16];
        for (var c = 0; c < 4; c++)
            for (var r = 0; r < 4; r++)
                o[c * 4 + r] = a[r] * b[c * 4] + a[4 + r] * b[c * 4 + 1] + a[8 + r] * b[c * 4 + 2] + a[12 + r] * b[c * 4 + 3];
        return o;
    }

    public static float[] Move(float x, float y, float z) { var o = One(); o[12] = x; o[13] = y; o[14] = z; return o; }
    public static float[] Scale(float x, float y, float z) { var o = One(); o[0] = x; o[5] = y; o[10] = z; return o; }
    public static float[] TurnX(float a) { var o = One(); float c = MathF.Cos(a), s = MathF.Sin(a); o[5] = c; o[6] = s; o[9] = -s; o[10] = c; return o; }
    public static float[] TurnY(float a) { var o = One(); float c = MathF.Cos(a), s = MathF.Sin(a); o[0] = c; o[2] = -s; o[8] = s; o[10] = c; return o; }
    public static float[] TurnZ(float a) { var o = One(); float c = MathF.Cos(a), s = MathF.Sin(a); o[0] = c; o[1] = s; o[4] = -s; o[5] = c; return o; }

    public static V3 Apply(float[] m, V3 p)
    {
        var w = m[3] * p.X + m[7] * p.Y + m[11] * p.Z + m[15];
        var k = w == 0 ? 1 : 1 / w;
        return new((m[0] * p.X + m[4] * p.Y + m[8] * p.Z + m[12]) * k, (m[1] * p.X + m[5] * p.Y + m[9] * p.Z + m[13]) * k,
            (m[2] * p.X + m[6] * p.Y + m[10] * p.Z + m[14]) * k);
    }
}

/// <summary>Where you look from. <see cref="Middle"/> and <see cref="Side"/>: where in the picture (0 top or left … 1) the point <see cref="At"/> sits.</summary>
public sealed record DeskCamera(V3 From, V3 At, float Fov = 24, float Middle = 0.5f, float Side = 0.5f)
{
    const float Rad = MathF.PI / 180;
    public V3 Ahead => (At - From).Unit();
    public V3 Right => Ahead.Cross(new V3(0, 1, 0)).Unit();
    public V3 Up => Right.Cross(Ahead);
    public float Half => MathF.Tan(Fov / 2 * Rad);

    /// <summary>For a picture <paramref name="wide"/> times as wide as high. The angle is up and down.</summary>
    public float[] Matrix(float wide)
    {
        V3 f = Ahead, right = Right, up = Up;
        float[] view = [right.X, up.X, -f.X, 0, right.Y, up.Y, -f.Y, 0, right.Z, up.Z, -f.Z, 0, -right.Dot(From), -up.Dot(From), f.Dot(From), 1];
        float t = 1 / Half, near = 2, far = 120;
        var p = new float[16];
        p[0] = t / wide; p[5] = t; p[10] = (far + near) / (near - far); p[11] = -1; p[14] = 2 * far * near / (near - far);
        p[8] = 1 - 2 * Side;
        p[9] = -(1 - 2 * Middle); // shifted, not tilted: everything keeps standing straight
        return M4.Mul(p, view);
    }

    /// <summary>Where a point of the room is in a picture of this size.</summary>
    public Point Spot(V3 p, Size size)
    {
        var c = M4.Apply(Matrix((float)(size.Width / size.Height)), p);
        return new((c.X + 1) / 2 * size.Width, (1 - c.Y) / 2 * size.Height);
    }

    /// <summary>How many points one unit of the room is, at the depth of <paramref name="p"/>.</summary>
    public double ScaleAt(V3 p, Size size) => size.Height / 2 / Half / MathF.Max(0.01f, (p - From).Dot(Ahead));

    public DeskCamera Toward(DeskCamera o, float t) => new(V3.Mix(From, o.From, t), V3.Mix(At, o.At, t), Fov + (o.Fov - Fov) * t, Middle + (o.Middle - Middle) * t, Side + (o.Side - Side) * t);
}
