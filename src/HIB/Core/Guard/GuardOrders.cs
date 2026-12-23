// H.I.B Guard: what a device may ask for over the sealed line (SPACE.md §23.4), and the state it is told. Read with a reader that makes
// no strings: typed text goes from the frame into one array, which is wiped after it was typed. Anything malformed is no order at all.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using HIB.Core.Roam;

namespace HIB.Core.Guard;

public enum GuardOrderKind : byte
{
    Drive = 1, Move, Rel, Button, Wheel, Key, Text, See, WakeScreen, Cad, Ping, UnlockRequest, UnlockApprove, UnlockEnroll,
    // From the service to its own worker only (never read from a device):
    LetGo = 100, Pill, Password,
}

/// <summary>One order. <see cref="Text"/> may be a password: <see cref="Wipe"/> it, never write it anywhere.</summary>
public sealed class GuardOrder
{
    public const int MaxText = 512;

    public GuardOrderKind Kind { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    /// <summary>The button, the HID usage, the width of the picture, or a ping's number.</summary>
    public long Code { get; init; }
    public bool On { get; init; }
    public char[] Text { get; init; } = [];
    /// <summary>§23.5: the nonce, and the signature or the public key. Neither is a secret.</summary>
    public string Nonce { get; init; } = "";
    public string Proof { get; init; } = "";

    /// <summary>It moves or presses something: only the device that drives may.</summary>
    public bool IsHand => Kind is GuardOrderKind.Move or GuardOrderKind.Rel or GuardOrderKind.Button or GuardOrderKind.Wheel or GuardOrderKind.Key
        or GuardOrderKind.Text or GuardOrderKind.WakeScreen or GuardOrderKind.Cad;

    public void Wipe() => CryptographicOperations.ZeroMemory(System.Runtime.InteropServices.MemoryMarshal.AsBytes(Text.AsSpan()));

    /// <summary>Only what it is, never what it holds.</summary>
    public override string ToString() => Kind.ToString();

    /// <summary>The order in a device's frame, or null.</summary>
    public static GuardOrder? Read(ReadOnlySpan<byte> json)
    {
        string? t = null, button = null;
        double x = 0, y = 0, n = 0, usage = 0, maxW = 0;
        bool? flag = null;
        string? display = null, nonce = null, proof = null;
        char[]? text = null;
        var kept = false;
        try
        {
            var r = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 4 });
            if (!r.Read() || r.TokenType != JsonTokenType.StartObject) return null;
            while (r.Read() && r.TokenType == JsonTokenType.PropertyName)
            {
                var what = r.ValueTextEquals("t"u8) ? 't' : r.ValueTextEquals("x"u8) || r.ValueTextEquals("dx"u8) ? 'x' : r.ValueTextEquals("y"u8) || r.ValueTextEquals("dy"u8) ? 'y'
                    : r.ValueTextEquals("b"u8) ? 'b' : r.ValueTextEquals("down"u8) || r.ValueTextEquals("on"u8) ? 'o' : r.ValueTextEquals("usage"u8) ? 'u'
                    : r.ValueTextEquals("s"u8) ? 's' : r.ValueTextEquals("maxW"u8) ? 'w' : r.ValueTextEquals("n"u8) ? 'n' : r.ValueTextEquals("display"u8) ? 'd'
                    : r.ValueTextEquals("nonce"u8) ? 'c' : r.ValueTextEquals("sig"u8) || r.ValueTextEquals("publicKey"u8) ? 'p' : ' ';
                if (!r.Read()) return null;
                switch (what)
                {
                    case 't' when r.TokenType == JsonTokenType.String && r.ValueSpan.Length <= 16: t = r.GetString(); break;
                    case 'b' when r.TokenType == JsonTokenType.String && r.ValueSpan.Length <= 16: button = r.GetString(); break;
                    case 'd' when r.TokenType == JsonTokenType.String && r.ValueSpan.Length <= 256: display = r.GetString(); break;
                    case 'c' when r.TokenType == JsonTokenType.String && r.ValueSpan.Length <= 64: nonce = r.GetString(); break;
                    case 'p' when r.TokenType == JsonTokenType.String && r.ValueSpan.Length <= 512: proof = r.GetString(); break;
                    case 'x' when r.TokenType == JsonTokenType.Number: x = r.GetDouble(); break;
                    case 'y' when r.TokenType == JsonTokenType.Number: y = r.GetDouble(); break;
                    case 'u' when r.TokenType == JsonTokenType.Number: usage = r.GetDouble(); break;
                    case 'w' when r.TokenType == JsonTokenType.Number: maxW = r.GetDouble(); break;
                    case 'n' when r.TokenType == JsonTokenType.Number: n = r.GetDouble(); break;
                    case 'o' when r.TokenType is JsonTokenType.True or JsonTokenType.False: flag = r.GetBoolean(); break;
                    case 's' when r.TokenType == JsonTokenType.String && text is null:
                        // Never longer than its bytes; what doesn't fit isn't cut, it's refused: half a password is a wrong one.
                        var room = new char[r.ValueSpan.Length];
                        text = room;
                        var length = r.CopyString(room);
                        if (length > MaxText) return null;
                        text = room[..length];
                        CryptographicOperations.ZeroMemory(System.Runtime.InteropServices.MemoryMarshal.AsBytes(room.AsSpan()));
                        break;
                    default: r.Skip(); break;
                }
            }
            if (r.TokenType != JsonTokenType.EndObject || r.Read()) return null;
            if (!double.IsFinite(x) || !double.IsFinite(y)) return null;
            static double Within(double v, double most) => Math.Clamp(v, -most, most);
            switch (t)
            {
                case "drive" when flag is { } on: return new() { Kind = GuardOrderKind.Drive, On = on };
                case "move": return new() { Kind = GuardOrderKind.Move, X = Within(x, 1e6), Y = Within(y, 1e6) };
                case "rel": return new() { Kind = GuardOrderKind.Rel, X = Within(x, 1e4), Y = Within(y, 1e4) };
                case "wheel": return new() { Kind = GuardOrderKind.Wheel, X = Within(x, 12000), Y = Within(y, 12000) };
                case "button" when flag is { } down && RoamButtons.Parse(button) is { } b: return new() { Kind = GuardOrderKind.Button, Code = (int)b, On = down };
                case "key" when flag is { } press && usage is > 0 and < int.MaxValue && RoamKeys.ToWindows((int)usage) is not null: return new() { Kind = GuardOrderKind.Key, Code = (int)usage, On = press };
                case "text" when text is { Length: > 0 }: kept = true; return new() { Kind = GuardOrderKind.Text, Text = text };
                case "see" when flag is { } see: return new() { Kind = GuardOrderKind.See, On = see, Code = maxW is >= 1 ? (int)Math.Clamp(maxW, 320, 3840) : 1600, Text = display?.ToCharArray() ?? [] };
                case "wakeScreen": return new() { Kind = GuardOrderKind.WakeScreen };
                case "cad": return new() { Kind = GuardOrderKind.Cad };
                case "ping": return new() { Kind = GuardOrderKind.Ping, Code = n is >= 0 and <= 1L << 53 ? (long)n : 0 };
                case "unlockRequest": return new() { Kind = GuardOrderKind.UnlockRequest };
                case "unlockApprove" when nonce is not null && proof is not null: return new() { Kind = GuardOrderKind.UnlockApprove, Nonce = nonce, Proof = proof };
                case "unlockEnroll" when proof is not null: return new() { Kind = GuardOrderKind.UnlockEnroll, Proof = proof };
                default: return null;
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or OverflowException) { return null; }
        finally { if (!kept && text is not null) CryptographicOperations.ZeroMemory(System.Runtime.InteropServices.MemoryMarshal.AsBytes(text.AsSpan())); }
    }

    // ---- between the service and its worker: a pipe only those two hold ----

    /// <summary>kind ‖ on ‖ x ‖ y ‖ code ‖ text (UTF-16). The caller wipes it when it held text.</summary>
    public byte[] ToWorker()
    {
        var b = new byte[26 + Text.Length * 2];
        b[0] = (byte)Kind;
        b[1] = On ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(2), X);
        BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(10), Y);
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(18), Code);
        for (var i = 0; i < Text.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(26 + i * 2), Text[i]);
        return b;
    }

    public static GuardOrder? FromService(ReadOnlySpan<byte> b)
    {
        if (b.Length < 26 || (b.Length - 26) % 2 != 0) return null;
        var text = new char[(b.Length - 26) / 2];
        for (var i = 0; i < text.Length; i++) text[i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(b[(26 + i * 2)..]);
        return new()
        {
            Kind = (GuardOrderKind)b[0], On = b[1] != 0, X = BinaryPrimitives.ReadDoubleLittleEndian(b[2..]), Y = BinaryPrimitives.ReadDoubleLittleEndian(b[10..]),
            Code = BinaryPrimitives.ReadInt64LittleEndian(b[18..]), Text = text,
        };
    }
}

public sealed record GuardScreen(string Id, double X, double Y, double W, double H, bool Main);

/// <summary>What is on the PC's screen now: whose desk, whether the window in front belongs to an admin program, who is signed in.</summary>
public sealed record GuardState(string Desk, bool Admin, string User, IReadOnlyList<GuardScreen> Screens)
{
    /// <summary>The lock or sign-in screen says "Press Ctrl+Alt+Delete" first.</summary>
    public bool WantsCad { get; init; }

    /// <summary>Where only the guard's hand reaches.</summary>
    public bool OnlyGuard => Desk != AtUser || Admin;
    /// <summary>The same in one word, for whoever is linked: an administrator's window counts as <c>uac</c>.</summary>
    public string Front => Desk == AtUser && Admin ? AtUac : Desk;

    public const string AtUser = "user", AtLock = "lock", AtSignIn = "signin", AtUac = "uac";

    /// <summary>Until the worker has looked.</summary>
    public static readonly GuardState Unknown = new(AtLock, false, "", []);

    /// <summary>Pictures go out only while it isn't the person's own desktop: that one H.I.B shows itself, under its own switch.</summary>
    public bool CanBeSeen => Desk != AtUser;

    static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <param name="drive"><c>on</c>: this device drives; <c>stopped</c>: someone pressed Stop at the PC less than a minute ago; else <c>off</c>.</param>
    public byte[] ToWire(bool unlock, string drive)
    {
        var screens = new JsonArray();
        foreach (var s in Screens) screens.Add(new JsonObject { ["id"] = s.Id, ["x"] = R(s.X), ["y"] = R(s.Y), ["w"] = R(s.W), ["h"] = R(s.H), ["main"] = s.Main });
        return JsonSerializer.SerializeToUtf8Bytes(new JsonObject
        {
            ["t"] = "state", ["desk"] = Desk, ["admin"] = Admin, ["user"] = User, ["screens"] = screens, ["unlock"] = unlock, ["drive"] = drive, ["cad"] = WantsCad,
        }, Plain);
    }

    static double R(double v) => double.IsFinite(v) ? Math.Round(v, 2) : 0;

    public static GuardState? Read(ReadOnlySpan<byte> json)
    {
        try
        {
            var o = JsonNode.Parse(json) as JsonObject;
            if (o?["t"]?.GetValue<string>() != "state") return null;
            var screens = new List<GuardScreen>();
            foreach (var s in o["screens"] as JsonArray ?? [])
                if (s is JsonObject i) screens.Add(new(i["id"]?.GetValue<string>() ?? "", D(i["x"]), D(i["y"]), D(i["w"]), D(i["h"]), i["main"]?.GetValue<bool>() ?? false));
            return new(o["desk"]?.GetValue<string>() ?? AtUser, o["admin"]?.GetValue<bool>() ?? false, o["user"]?.GetValue<string>() ?? "", screens) { WantsCad = o["cad"]?.GetValue<bool>() ?? false };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { return null; }
        static double D(JsonNode? n) => n?.GetValue<double>() ?? 0;
    }

    public bool Same(GuardState o) => Desk == o.Desk && Admin == o.Admin && User == o.User && WantsCad == o.WantsCad && System.Linq.Enumerable.SequenceEqual(Screens, o.Screens);
}

/// <summary>0x01 ‖ u32 seq ‖ u16 w ‖ u16 h ‖ f32 cursorX ‖ f32 cursorY ‖ JPEG, little-endian.</summary>
public static class GuardPicture
{
    public const byte Mark = 1;
    public const int Head = 17;

    public static byte[] Make(uint seq, int w, int h, float cursorX, float cursorY, ReadOnlySpan<byte> jpeg)
    {
        var b = new byte[Head + jpeg.Length];
        b[0] = Mark;
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(1), seq);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(5), (ushort)w);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(7), (ushort)h);
        BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(9), cursorX);
        BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(13), cursorY);
        jpeg.CopyTo(b.AsSpan(Head));
        return b;
    }

    public static (uint Seq, int W, int H, float X, float Y, byte[] Jpeg)? Read(ReadOnlySpan<byte> b) => b.Length <= Head || b[0] != Mark ? null
        : (BinaryPrimitives.ReadUInt32LittleEndian(b[1..]), BinaryPrimitives.ReadUInt16LittleEndian(b[5..]), BinaryPrimitives.ReadUInt16LittleEndian(b[7..]),
           BinaryPrimitives.ReadSingleLittleEndian(b[9..]), BinaryPrimitives.ReadSingleLittleEndian(b[13..]), b[Head..].ToArray());
}
