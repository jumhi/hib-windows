// H.I.B (docs/SPACE.md §34): what plays on every device, and how it moves from one to another: the messages, counting on without comparing
// clocks, what can go where, and that nobody ends up with silence. Pure; the same rules as the Mac's MusicLogic.swift.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HIB.Core.Link;

namespace HIB.Core.Music;

public sealed record MusicPlayer(string Id)
{
    public string App { get; init; } = "";
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public bool Playing { get; init; }
    /// <summary>Milliseconds. Long 0: not known, or live. Speed in hundredths.</summary>
    public long At { get; init; }
    public long Long { get; init; }
    public int Speed { get; init; } = 100;
    /// <summary>The first 16 hex digits of the picture's SHA-256, or nothing.</summary>
    public string Art { get; init; } = "";
    public IReadOnlyList<string> Can { get; init; } = [];
    public IReadOnlyList<string> Moves { get; init; } = [];
    /// <summary>Where its sound is played right now, if that is another device.</summary>
    public string? On { get; init; }
    /// <summary>When this was true, in seconds of this computer's own clock that never jumps.</summary>
    public double Heard { get; init; }

    public static MusicPlayer? Read(JsonElement d, double heard)
    {
        if (d.Str("id") is not { Length: > 0 and <= 100 } id) return null;
        string Text(string k) => d.Str(k) is { } s ? s.Length > 200 ? s[..200] : s : "";
        long Num(string k, long usual = 0) => d.Double(k) is { } n && double.IsFinite(n) && n >= 0 ? (long)Math.Min(n, 1e12) : usual;
        var art = Text("art");
        return new MusicPlayer(id)
        {
            App = Text("app"), Title = Text("title"), Artist = Text("artist"), Album = Text("album"), Playing = d.Bool("playing") ?? false, At = Num("at"), Long = Num("long"), Speed = (int)Math.Clamp(Num("speed", 100), 10, 400),
            Art = art.Length == 16 && art.All(char.IsAsciiHexDigit) ? art.ToLowerInvariant() : "", Can = d.StrList("can").Take(12).ToList(), Moves = d.StrList("moves").Take(6).ToList(),
            On = d.Str("on") is { Length: > 0 and <= 100 } on ? on : null, Heard = heard,
        };
    }

    public JsonObject Wire(double now)
    {
        static JsonArray Words(IEnumerable<string> w) => new(w.Select(x => (JsonNode)x!).ToArray());
        var d = new JsonObject
        {
            ["id"] = Id, ["app"] = App, ["title"] = Title, ["artist"] = Artist, ["album"] = Album, ["playing"] = Playing, ["at"] = Place(now), ["long"] = Long, ["speed"] = Speed, ["art"] = Art, ["can"] = Words(Can), ["moves"] = Words(Moves),
        };
        if (On is not null) d["on"] = On;
        return d;
    }

    /// <summary>Where it is now: counted on from when it was heard.</summary>
    public long Place(double now)
    {
        var p = Playing ? At + (long)Math.Round(Math.Max(0, now - Heard) * 1000 * Speed / 100) : At;
        return Long > 0 ? Math.Min(p, Long) : p;
    }

    /// <summary>The same but for the time that goes by.</summary>
    public bool Same(MusicPlayer o) => (Id, App, Title, Artist, Album, Playing, Long, Speed, Art, On) == (o.Id, o.App, o.Title, o.Artist, o.Album, o.Playing, o.Long, o.Speed, o.Art, o.On) && Can.SequenceEqual(o.Can) && Moves.SequenceEqual(o.Moves);
}

public sealed record MusicState
{
    public const int Most = 6;
    public static readonly TimeSpan Forget = TimeSpan.FromMinutes(30);
    /// <summary>−1: can't be read or set there.</summary>
    public int Volume { get; init; } = -1;
    public bool Muted { get; init; }
    public IReadOnlyList<MusicPlayer> Players { get; init; } = [];

    public static MusicState Read(JsonElement d, double heard) => new()
    {
        Volume = Math.Clamp(d.Int("volume") ?? -1, -1, 100), Muted = d.Bool("muted") ?? false, Players = d.Arr("players").Select(p => MusicPlayer.Read(p, heard)).OfType<MusicPlayer>().Take(Most).ToList(),
    };
    public JsonObject Wire(double now) => new() { ["volume"] = Volume, ["muted"] = Muted, ["players"] = new JsonArray(Players.Select(p => (JsonNode)p.Wire(now)).ToArray()) };

    /// <summary>Worth telling the others: something changed, or somebody jumped to another place. Never because time goes by.</summary>
    public bool Differs(MusicState o, double now)
        => Volume != o.Volume || Muted != o.Muted || Players.Count != o.Players.Count || Players.Zip(o.Players).Any(p => !p.First.Same(p.Second) || Math.Abs(p.First.Place(now) - p.Second.Place(now)) > 2000);
    public MusicState With(string player, Func<MusicPlayer, MusicPlayer> f) => this with { Players = Players.Select(p => p.Id == player ? f(p) : p).ToList() };
}

/// <summary>A song's address. Whoever gets it builds the address itself, and never opens anything else that comes in a message.</summary>
public sealed record MusicLink(string Kind, string Value)
{
    public static MusicLink? Page(Uri? u)
    {
        if (u is not { Scheme: "http" or "https", UserInfo: "", Host.Length: > 0 } || u.AbsoluteUri.Length > 2000) return null;
        var host = u.Host.ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];
        var parts = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (host == "youtu.be" && parts is [var s, ..] && Song(s)) return new("youtube", s);
        if (host is "youtube.com" or "music.youtube.com" or "m.youtube.com")
        {
            foreach (var q in u.Query.TrimStart('?').Split('&')) if (q.StartsWith("v=", StringComparison.Ordinal) && Song(q[2..])) return new("youtube", q[2..]);
            if (parts is ["shorts" or "live", var v, ..] && Song(v)) return new("youtube", v);
        }
        return new("web", u.AbsoluteUri);
    }
    public static bool Song(string s) => s.Length == 11 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public static MusicLink? Read(JsonElement? any)
    {
        if (any is not { } d) return null;
        return d.Str("kind") switch
        {
            "youtube" when d.Str("id") is { } i && Song(i) => new("youtube", i),
            "web" when d.Str("url") is { Length: <= 2000 } s && Uri.TryCreate(s, UriKind.Absolute, out var u) && u is { Scheme: "http" or "https", Host.Length: > 0, UserInfo: "" } => new("web", u.AbsoluteUri),
            "search" when d.Str("app") is "lahn" or "spotify" => new("search", d.Str("app")!),
            _ => null,
        };
    }
    public JsonObject Wire() => new() { ["kind"] = Kind, [Kind switch { "youtube" => "id", "web" => "url", _ => "app" }] = Value };

    /// <summary>What a computer opens: Lahn when it is there, else the browser at the right second. Null: a computer can't look for a song.</summary>
    public string? Address(long ms, bool lahn) => Kind switch
    {
        "youtube" => lahn ? $"lahn://play?v={Value}" : $"https://www.youtube.com/watch?v={Value}&t={Math.Max(0, ms / 1000)}s",
        "web" => Value,
        _ => null,
    };
}

/// <summary>What happens when the bubble is let go over a device; it is said before.</summary>
public readonly record struct MusicDrop(string Kind, string Words)
{
    public static readonly MusicDrop Open = new("open", "Plays there"), Sound = new("sound", "Sound only"), Back = new("back", "Back here");
    public static MusicDrop No(string why) => new("no", why);
    public bool Takes => Kind != "no";
}

public sealed record MusicSeat(string Device, MusicPlayer Player) { public string Id => Device + "|" + Player.Id; }

public static class MusicRules
{
    public const string Here = "It plays here";
    public static string Words(string? why, string to) => why switch
    {
        "notFound" => $"The song wasn't found on {to}",
        "noApp" => $"{to} has no app for it",
        "cant" => "This one can't go there",
        "silent" => "This app keeps its sound to itself",
        "off" => $"That is switched off on {to}",
        "busy" => "Something else is moving right now",
        "locked" => $"{to} is locked",
        "unreachable" => $"{to} isn't in reach",
        "timeout" => $"{to} didn't answer",
        "gone" => "It stopped playing",
        _ => "That didn't work",
    };

    public sealed record Device(string Id) { public bool Online { get; init; } = true; public bool Phone { get; init; } public bool Music { get; init; } = true; public bool Sound { get; init; } }

    public static MusicDrop Drop(MusicPlayer p, Device from, Device to, bool mayOpen = true)
    {
        if (to.Id == from.Id) return p.On is not null ? MusicDrop.Back : MusicDrop.No(Here);
        if (p.On == to.Id) return MusicDrop.No(Here);
        if (!to.Online) return MusicDrop.No("Not connected");
        if (!to.Music) return MusicDrop.No("Not there yet");
        // Lahn and Spotify on a computer don't say which song it is: only a phone can look for it.
        var named = !from.Phone && p.App.ToLowerInvariant() is "lahn" or "spotify";
        if (mayOpen && p.Moves.Contains("open") && (!named || to.Phone)) return MusicDrop.Open;
        if (p.Moves.Contains("sound") && to.Sound) return MusicDrop.Sound;
        return MusicDrop.No(p.Moves.Contains("sound") ? "No sound from others there" : "Can't move");
    }

    /// <summary>The song that was asked for: its length fits, or with a length nobody knows its title.</summary>
    public static bool Same(MusicPlayer p, string title, long length)
        => p.Playing && (length > 0 && p.Long > 0 ? Math.Abs(p.Long - length) <= 3000 : title.Length > 0 && Plain(p.Title) == Plain(title));

    /// <summary>Without capitals and what stands in brackets.</summary>
    public static string Plain(string t)
    {
        var b = new StringBuilder();
        var deep = 0;
        foreach (var c in t.ToLowerInvariant())
            if ("([{".Contains(c)) deep++;
            else if (")]}".Contains(c)) deep = Math.Max(0, deep - 1);
            else if (deep == 0) b.Append(c);
        var s = string.Join(' ', b.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return s.Length == 0 ? t.ToLowerInvariant() : s;
    }

    /// <summary>All players of all devices, one after the other: what plays first, then what was heard last.</summary>
    public static List<MusicSeat> Row(IReadOnlyDictionary<string, MusicState> all, IReadOnlyList<string> first)
    {
        int Rank(string d) { for (var i = 0; i < first.Count; i++) if (first[i] == d) return i; return first.Count; }
        return all.SelectMany(s => s.Value.Players.Select((p, i) => (Seat: new MusicSeat(s.Key, p), At: i)))
            .OrderByDescending(x => x.Seat.Player.Playing).ThenBy(x => x.At).ThenBy(x => Rank(x.Seat.Device)).ThenBy(x => x.Seat.Id, StringComparer.Ordinal).Select(x => x.Seat).ToList();
    }

    /// <summary>The bubble stays two minutes after the last sound.</summary>
    public static bool Shows(bool playing, double? last, double now) => playing || last is { } l && now - l < 120;
    public static string Clock(long ms) { var s = ms / 1000; return s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}"; }
}

/// <summary>One move, seen from the device that lets go. It goes on playing until the other one really plays.</summary>
public sealed class MusicLeaving(string id, string to, double began)
{
    public const double Patience = 15;
    public string Id => id;
    public string To => to;
    public bool Over { get; private set; }

    /// <summary>"wait", "pause", or "stay" with why.</summary>
    public (string Step, string? Why) Heard(string state, string? why)
    {
        if (Over || state is not ("playing" or "failed")) return ("wait", null);
        Over = true;
        return state == "playing" ? ("pause", null) : ("stay", why ?? "failed");
    }
    public (string Step, string? Why) Passed(double now, bool linked)
    {
        if (Over || linked && now - began < Patience) return ("wait", null);
        Over = true;
        return ("stay", linked ? "timeout" : "unreachable");
    }
}
