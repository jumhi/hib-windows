// H.I.B: when the user has finished speaking, and when the assistant leaves because nobody speaks any more. Only numbers, no sound.
namespace HIB.Features.PhoneAgent;

/// <summary>Listens to how loud it is, a little at a time, and knows when a sentence began and when it is over.</summary>
public sealed class TurnTaker
{
    /// <summary>So long a pause ends a turn. Long enough to breathe and to look for a word.</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromSeconds(1.6);
    /// <summary>A short sound isn't speech, and nobody speaks longer than this at once.</summary>
    public static readonly TimeSpan Shortest = TimeSpan.FromMilliseconds(260), Longest = TimeSpan.FromSeconds(60);

    /// <summary>The room is as loud as its quietest moment of the last seconds: words have gaps between them, a fan has none.</summary>
    static readonly TimeSpan RoomKnown = TimeSpan.FromSeconds(3);
    readonly Queue<(double Level, double Seconds)> _lately = new();
    double _known, _quiet, _loud, _spoken;
    public bool Speaks { get; private set; }

    public enum Heard { Nothing, Began, Speaking, Ended }

    /// <param name="level">The loudness of this bit, 0 to 1 (root mean square).</param>
    public Heard Take(double level, double seconds)
    {
        _lately.Enqueue((level, seconds));
        for (_known += seconds; _known > RoomKnown.TotalSeconds;) _known -= _lately.Dequeue().Seconds;
        var room = _lately.Count == 0 ? level : _lately.Min(l => l.Level);
        var loud = level > Math.Max(0.010, room * (Speaks ? 1.9 : 2.8));
        if (!Speaks)
        {
            _loud = loud ? _loud + seconds : Math.Max(0, _loud - seconds * 2);
            if (_loud < 0.12) return Heard.Nothing;
            (Speaks, _quiet, _spoken) = (true, 0, _loud);
            return Heard.Began;
        }
        _spoken += seconds;
        _quiet = loud ? 0 : _quiet + seconds;
        if (_quiet < Pause.TotalSeconds && _spoken < Longest.TotalSeconds) return Heard.Speaking;
        var enough = _spoken - _quiet >= Shortest.TotalSeconds;
        (Speaks, _loud, _quiet) = (false, 0, 0);
        return enough ? Heard.Ended : Heard.Nothing;
    }
    public void Forget() => (Speaks, _loud, _quiet, _spoken) = (false, 0, 0, 0);
}

/// <summary>Nobody says anything: it leaves by itself, and says so for the last five seconds.</summary>
public static class Leaving
{
    public static readonly int[] Choices = [10, 20, 45, 0];
    public const int Usual = 20, Shows = 5;
    public static string Words(int seconds) => seconds == 0 ? "Never" : $"{seconds} seconds";

    /// <summary>Seconds left to show, or null while it isn't close; 0: it leaves now.</summary>
    public static int? In(int after, double quiet) => after <= 0 ? null : after - quiet is var left && left <= 0 ? 0 : left <= Shows ? (int)Math.Ceiling(left) : null;
}

public static class TalkSound
{
    public const int Rate = 16_000;
    public static double Level(ReadOnlySpan<short> s) { if (s.Length == 0) return 0; double sum = 0; foreach (var x in s) sum += (double)x * x; return Math.Sqrt(sum / s.Length) / 32768; }

    /// <summary>A small WAV of one voice.</summary>
    public static byte[] Wav(IReadOnlyList<short[]> parts)
    {
        var n = parts.Sum(p => p.Length) * 2;
        using var m = new MemoryStream(44 + n);
        using var w = new BinaryWriter(m);
        w.Write("RIFF"u8); w.Write(36 + n); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(n);
        foreach (var p in parts) w.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes<short>(p));
        w.Flush();
        return m.ToArray();
    }
}
