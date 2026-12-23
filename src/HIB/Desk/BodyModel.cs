// H.I.B Desk: a device's body, made on the Mac from real measurements (hib-android tools/bodies) and stored small.
// The same format and the same files as in the phone app ("HIB1"). Nothing here knows about OpenGL or Avalonia.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace HIB.Desk;

public enum BodyPartKind { Still = 0, Lid = 1, Fan = 2 }

public enum BodyMeshType { Solid = 0, Light = 1, Screen = 2, BlackGlass = 3, Keys = 4, Holes = 5, Sheen = 6, Shade = 7 }

/// <summary>One material of one part. Points are 16 bytes each: position (u16×3 + pad), normal (i8×3 + pad), picture place (u16×2).</summary>
public sealed class BodyMesh
{
    public required BodyMeshType Type { get; init; }
    /// <summary>1: painted like the side of the device, 2: like its back.</summary>
    public required int Role { get; init; }
    public required bool Lamp { get; init; }
    public required bool Coat { get; init; }
    /// <summary>Linear red, green, blue, metal, rough, how much black is in the paint, own light ×3, strength.</summary>
    public required float[] Numbers { get; init; }
    public required float[] Low { get; init; }
    public required float[] Size { get; init; }
    public required byte[] Points { get; init; }
    public required byte[] Order { get; init; }
    public int OrderCount => Order.Length / 2;
    /// <summary>Things that lie on top of something and never hide it.</summary>
    public bool Thin => Type is BodyMeshType.Keys or BodyMeshType.Holes or BodyMeshType.Sheen or BodyMeshType.Shade;
}

public sealed record BodyPart(BodyPartKind Kind, float[] Pivot, IReadOnlyList<BodyMesh> Meshes);

public sealed class BodyModel
{
    public const int PointBytes = 16;
    const int Magic = 0x31424948; // "HIB1"
    const int Most = 4_000_000;

    /// <summary>Half its width and its height in the room's units.</summary>
    public float Half { get; private init; }
    public float Tall { get; private init; }
    /// <summary>The glass as its part sees it: middle x, middle y, half width, half height; and how far forward.</summary>
    public float[] Glass { get; private init; } = new float[4];
    public float Front { get; private init; }
    /// <summary>How much further back the top of the glass is than its bottom.</summary>
    public float Lean { get; private init; }
    /// <summary>The lid's angle when it's open.</summary>
    public float Open { get; private init; }
    public IReadOnlyList<BodyPart> Parts { get; private init; } = Array.Empty<BodyPart>();

    /// <summary>Throws <see cref="InvalidDataException"/> for anything that isn't a whole body.</summary>
    public static BodyModel Read(byte[] bytes)
    {
        try
        {
            using var r = new BinaryReader(new MemoryStream(bytes));
            if (r.ReadInt32() != Magic) throw new InvalidDataException("Not a body");
            float[] Floats(int n) { var f = new float[n]; for (var i = 0; i < n; i++) f[i] = r.ReadSingle(); return f; }
            byte[] Cut(int n)
            {
                if (n is < 0 or > Most) throw new InvalidDataException("Not a body");
                var b = r.ReadBytes(n);
                return b.Length == n ? b : throw new InvalidDataException("A body that was cut off");
            }
            var head = Floats(8);
            var parts = new List<BodyPart>();
            for (int i = 0, n = r.ReadByte(); i < n; i++)
            {
                var kind = (BodyPartKind)r.ReadByte();
                var pivot = Floats(16);
                var meshes = new List<BodyMesh>();
                for (int j = 0, m = r.ReadByte(); j < m; j++)
                {
                    int type = r.ReadByte(), role = r.ReadByte(), flags = r.ReadByte();
                    r.ReadByte();
                    float[] numbers = Floats(10), low = Floats(3), size = Floats(3);
                    int points = r.ReadInt32(), order = r.ReadInt32();
                    if (points is < 0 or > 65535 || order < 0) throw new InvalidDataException("Not a body");
                    meshes.Add(new BodyMesh
                    {
                        Type = (BodyMeshType)type, Role = role, Lamp = (flags & 1) != 0, Coat = (flags & 2) != 0,
                        Numbers = numbers, Low = low, Size = size, Points = Cut(points * PointBytes), Order = Cut(checked(order * 2)),
                    });
                }
                parts.Add(new BodyPart(kind, pivot, meshes));
            }
            // A phone leans back on its stand, and says where its glass is as if it lay flat: its own screen tells where it is.
            if (head[3] == 0 && parts.SelectMany(p => p.Meshes).FirstOrDefault(m => m.Type == BodyMeshType.Screen) is { } screen)
            {
                (head[3], head[5]) = (screen.Low[1] + screen.Size[1] / 2, screen.Size[1] / 2);
                return new BodyModel { Half = head[0], Tall = head[1], Glass = head[2..6], Front = screen.Low[2] + screen.Size[2], Lean = screen.Size[2], Open = head[7], Parts = parts };
            }
            return new BodyModel { Half = head[0], Tall = head[1], Glass = head[2..6], Front = head[6], Open = head[7], Parts = parts };
        }
        catch (Exception e) when (e is EndOfStreamException or OverflowException) { throw new InvalidDataException("A body that was cut off", e); }
    }
}
