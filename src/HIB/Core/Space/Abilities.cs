// H.I.B Space (docs/SPACE.md §32.1): who understands what. One list of words, the same on every link: what isn't on a device's list is
// never sent to it, because an older app would take it for something else.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using HIB.Core.Link;

namespace HIB.Core.Space;

public sealed class Abilities
{
    public const string Style = "style", Music = "music", Sound = "sound", Files = "files", Near = "near", Gaze = "gaze", Air = "air";

    readonly LinkServer _phone;
    readonly PeerNetwork _net;
    readonly object _gate = new();
    readonly List<(string Word, Func<bool> On)> _own = [];
    IReadOnlyList<string>? _phones;

    public Abilities(LinkServer phone, PeerNetwork net)
    {
        (_phone, _net) = (phone, net);
        phone.ConnectionChanged += (_, on) => { if (!on) lock (_gate) _phones = null; };
        phone.MessageReceived += OnPhone;
        net.LinkUp += l => Met?.Invoke(l.PeerId);
        net.HelloAgain += (l, had) => { if (!had.SequenceEqual(l.Hello?.Can ?? [])) Met?.Invoke(l.PeerId); };
    }

    /// <summary>A device is linked and has said what it understands, or says something else now. Its link's thread: be quick.</summary>
    public event Action<string>? Met;
    /// <summary>What this computer understands is another list now.</summary>
    public event Action? OwnChanged;

    /// <summary>One more word, for as long as <paramref name="on"/> says so (the person can switch it off here).</summary>
    public void Add(string word, Func<bool> on) { lock (_gate) _own.Add((word, on)); }

    public IReadOnlyList<string> Own { get { lock (_gate) return _own.Where(w => w.On()).Select(w => w.Word).ToList(); } }

    /// <summary>A switch behind one of the words was turned: every link hears the new list.</summary>
    public void Tell()
    {
        OwnChanged?.Invoke();
        foreach (var l in _net.Links) _ = l.SayHelloAgainAsync();
    }

    public IReadOnlyList<string> Of(string device)
    {
        if (device == SpaceIds.Phone) lock (_gate) return _phones ?? [];
        return _net.Get(device)?.Hello?.Can ?? [];
    }
    public bool Has(string device, string word) => Of(device).Contains(word);

    void OnPhone(object? s, LinkMessageEventArgs e)
    {
        if (e.Type != "device") return;
        var can = Read(e.Data);
        lock (_gate)
        {
            if (_phones is { } had && had.SequenceEqual(can)) return;
            _phones = can;
        }
        Met?.Invoke(SpaceIds.Phone);
    }

    /// <summary>Unknown words are kept and mean nothing; nonsense is left out.</summary>
    public static IReadOnlyList<string> Read(JsonElement data) => data.StrList("can").Where(w => w.Length is > 0 and <= 40).Distinct().Take(40).ToList();
}
