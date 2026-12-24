// H.I.B (docs/SPACE.md §27): carry on where you were. Who comes to this computer is asked whether to go on with the page or document that was in
// front on the one they left. The address leaves that computer only after a yes. The same rules as the Mac's HandoffLogic.swift.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using HIB.Core.Link;
using HIB.Core.Space;

namespace HIB.Core.Everyday;

public static class HandoffRules
{
    public const double Gap = 300, Away = 120, Fresh = 900;
    static readonly string[] Private = ["incognito", "inprivate", "private browsing", "(private)", "— private", "التصفح المتخفي"];

    public static bool IsPrivate(string? words) => words is not null && Private.Any(p => words.Contains(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>What stands in a browser's address bar as a page: browsers leave "https://" out.</summary>
    public static Uri? Address(string? typed)
    {
        var t = typed?.Trim();
        if (string.IsNullOrEmpty(t) || t.Length > 4000 || t.Any(char.IsWhiteSpace)) return null;
        if (!t.Contains("://", StringComparison.Ordinal)) t = "https://" + t;
        return Uri.TryCreate(t, UriKind.Absolute, out var u) ? u : null;
    }

    /// <summary>Only the site is named; null: this isn't offered.</summary>
    public static string? Site(Uri? url, string title)
    {
        if (url is not { Scheme: "http" or "https", UserInfo: "" } || url.AbsoluteUri.Length > 4000 || IsPrivate(title)) return null;
        var h = url.Host.ToLowerInvariant();
        if (!h.Contains('.') || h == "127.0.0.1" || h.EndsWith(".local", StringComparison.Ordinal) || h.EndsWith(".localhost", StringComparison.Ordinal)) return null;
        return h.StartsWith("www.", StringComparison.Ordinal) ? h[4..] : h;
    }

    public static Uri? Opens(string? s) => s is { Length: > 0 and <= 4000 } && Uri.TryCreate(s, UriKind.Absolute, out var u) && u is { Scheme: "http" or "https", Host.Length: > 0 } ? u : null;
}

/// <summary>Offered once, not too often, and quiet for whoever doesn't want it.</summary>
public sealed class HandoffManners
{
    public List<string> Offered { get; set; } = [];
    public double Last { get; set; } = -1e9;
    public int Refused { get; set; }

    /// <summary>Null: not at all. True: with a pop-up; false: it only stands in H.I.B's window.</summary>
    /// <param name="follows">The device he left found out that he is here (§36.4): once a minute at most, and the same page may
    /// come along again.</param>
    public bool? Offer(string key, double now, bool follows = false)
    {
        if (!follows && Offered.Contains(key)) return null;
        var loud = now - Last >= (follows ? FollowRules.Between : HandoffRules.Gap) && Refused < 3;
        Offered.Remove(key);
        Offered.Add(key);
        if (Offered.Count > 40) Offered.RemoveAt(0);
        if (loud) Last = now;
        return loud;
    }
    public void Answered(bool yes) => Refused = yes ? 0 : Refused + 1;
}

public sealed record HandoffOffer(string Key, string From, string Name, string What, bool IsFile, DateTime At)
{
    /// <summary>He just came here (§36.4): it is shown larger, to be seen from two steps away.</summary>
    public bool Follows { get; init; }
}

public sealed class Handoff : IDisposable
{
    readonly LinkBus _bus;
    readonly SpaceEngine _space;
    readonly EverydayStore _store;
    readonly string _salt = Guid.NewGuid().ToString("N");
    readonly object _gate = new();
    bool _used;
    DateTime _leftAt = DateTime.UtcNow;
    (string Id, DateTime At)? _asked;
    (string Key, string From, DateTime At)? _taking;
    (string Key, Uri Url, DateTime At)? _told;
    (JsonObject What, DateTime At)? _left;
    readonly Dictionary<string, DateTime> _expected = [];

    public Handoff(LinkBus bus, SpaceEngine space, EverydayStore store)
    {
        (_bus, _space, _store) = (bus, space, store);
        bus.Heard += OnHeard;
    }

    public bool On { get => !_store.Data.NoHandoff; set { _store.Change(d => d.NoHandoff = !value); if (!value) Standing = null; Changed?.Invoke(); } }
    /// <summary>The page in front here and its window's words (Windows; tests give their own).</summary>
    public Func<Task<(Uri Url, string Title, string App)?>> Front { get; set; } = () => Task.FromResult<(Uri, string, string)?>(null);
    public Action<string> Open { get; set; } = HIB.Core.Platform.PlatformShell.Open;
    public TimeSpan Settles { get; set; } = TimeSpan.FromSeconds(1.5);

    /// <summary>Still there to be taken.</summary>
    public HandoffOffer? Standing { get; private set; }
    /// <summary>Something can be carried on; true: say so with a pop-up. Any thread.</summary>
    public event Action<HandoffOffer, bool>? Offered;
    public event Action? Changed;
    public event Action<string>? Log;

    /// <summary>This computer is in use, or not: every couple of seconds.</summary>
    public void InUse(bool on)
    {
        lock (_gate)
        {
            if (on == _used) return;
            _used = on;
            if (!on) { _leftAt = DateTime.UtcNow; return; }
            if (!On || (DateTime.UtcNow - _leftAt).TotalSeconds < HandoffRules.Away) return;
        }
        Arrived?.Invoke();
        _ = AskAsync();
    }
    public event Action? Arrived;

    // ---------------- follow me (§36.4) ----------------

    /// <summary>Nothing is offered on a locked screen: it waits there until it is unlocked.</summary>
    public Func<bool> Locked { get; set; } = () => false;
    /// <summary>A device took what was in front here.</summary>
    public event Action<string>? Taken;

    /// <summary>That device asked whether somebody is here: what it has may come without being asked for, for so long.</summary>
    public void Expect(string from, TimeSpan time) { lock (_gate) _expected[from] = DateTime.UtcNow + time; }
    bool IsExpected(string from) { lock (_gate) return _expected.TryGetValue(from, out var until) && DateTime.UtcNow < until; }

    /// <summary>Notes what is in front here while it can still be read; behind the lock it can't.</summary>
    public async Task LookAsync()
    {
        var here = On ? await HereAsync().ConfigureAwait(false) : null;
        lock (_gate) _left = here is null ? null : (here, DateTime.UtcNow);
    }
    public bool HasLeft { get { lock (_gate) return _left is { } l && (DateTime.UtcNow - l.At).TotalMinutes < 30; } }
    /// <summary>He is there now: that device offers it to him. Only the site's name goes along.</summary>
    public Task<bool> BringAsync(string to)
    {
        JsonObject what;
        lock (_gate) { if (_left is not { } l || !On) return Task.FromResult(false); what = (JsonObject)l.What.DeepClone(); _left = null; }
        return _bus.SendAsync(to, "nowHas", what);
    }

    public async Task AskAsync()
    {
        await Task.Delay(Settles).ConfigureAwait(false); // only passing through isn't arriving
        lock (_gate) if (!_used) return;
        if (_space.LastUsed(HandoffRules.Fresh) is not { } from || _space.Network.Get(from) is not { Hello.Clip: > 0 }) return;
        lock (_gate) _asked = (from, DateTime.UtcNow);
        await _bus.SendAsync(from, "nowAsk", new JsonObject()).ConfigureAwait(false);
    }

    void OnHeard(string from, string type, JsonElement d)
    {
        switch (type)
        {
            case "nowAsk": _ = Task.Run(async () => await _bus.SendAsync(from, "nowHas", (On ? await HereAsync().ConfigureAwait(false) : null) ?? []).ConfigureAwait(false)); break;
            case "nowHas":
                if (d.Str("key") is not { Length: > 0 and < 100 } key || d.Str("what") is not { Length: > 0 } what || !On) return;
                bool asked, comes = IsExpected(from);
                lock (_gate) { asked = _asked is { } a && a.Id == from && (DateTime.UtcNow - a.At).TotalSeconds <= 5; if (asked) _asked = null; }
                if (!asked && !comes) return;
                var o = new HandoffOffer(key, from, _space.Find(from)?.Name ?? from, what.Length > 80 ? what[..80] : what, d.Str("kind") == "file", DateTime.UtcNow) { Follows = !asked };
                if (Locked()) _ = OfferLaterAsync(o); else Offer(o);
                break;
            case "nowGet":
                (string Key, Uri Url, DateTime At)? told;
                lock (_gate) told = _told;
                if (!On || told is not { } t || t.Key != d.Str("key") || (DateTime.UtcNow - t.At).TotalMinutes > 30) return;
                _ = _bus.SendAsync(from, "nowTake", new JsonObject { ["key"] = t.Key, ["url"] = t.Url.AbsoluteUri });
                Log?.Invoke($"[handoff] {from} took it (page)");
                Taken?.Invoke(from);
                break;
            case "nowTake":
                lock (_gate) { if (_taking is not { } k || k.Key != d.Str("key") || k.From != from || (DateTime.UtcNow - k.At).TotalSeconds > 15) return; _taking = null; }
                if (HandoffRules.Opens(d.Str("url")) is { } url) Open(url.AbsoluteUri);
                break;
        }
    }

    async Task<JsonObject?> HereAsync()
    {
        try
        {
            if (await Front().ConfigureAwait(false) is not { } f || HandoffRules.Site(f.Url, f.Title) is not { } site) return null;
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_salt + f.Url.AbsoluteUri)))[..12];
            lock (_gate) _told = (key, f.Url, DateTime.UtcNow);
            return new JsonObject { ["key"] = key, ["app"] = f.App, ["kind"] = "page", ["what"] = site };
        }
        catch (Exception ex) { Log?.Invoke("[handoff] couldn't look: " + ex.GetType().Name); return null; }
    }

    async Task OfferLaterAsync(HandoffOffer o)
    {
        for (var until = DateTime.UtcNow.AddMinutes(10); DateTime.UtcNow < until; await Task.Delay(Watches).ConfigureAwait(false))
            if (!Locked()) { Offer(o); return; }
    }
    public TimeSpan Watches { get; set; } = TimeSpan.FromSeconds(1);

    void Offer(HandoffOffer o)
    {
        bool? loud = null;
        _store.Change(d => loud = d.Manners.Offer(o.Key, (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds, o.Follows));
        if (loud is not { } l) return;
        Standing = o;
        Log?.Invoke($"[handoff] {o.From} has a {(o.IsFile ? "file" : "page")} in front, {(l ? "offered" : "standing by")}");
        Offered?.Invoke(o, l);
        Changed?.Invoke();
        _ = Task.Delay(TimeSpan.FromMinutes(10)).ContinueWith(_ => { if (Standing == o) { Standing = null; Changed?.Invoke(); } }, TaskScheduler.Default);
    }

    public async Task<bool> TakeAsync(HandoffOffer o)
    {
        Standing = null;
        _store.Change(d => d.Manners.Answered(true));
        Changed?.Invoke();
        lock (_gate) _taking = (o.Key, o.From, DateTime.UtcNow);
        return await _bus.SendAsync(o.From, "nowGet", new JsonObject { ["key"] = o.Key }).ConfigureAwait(false);
    }
    public void Refuse() => _store.Change(d => d.Manners.Answered(false));

    public void Dispose() => _bus.Heard -= OnHeard;
}

/// <summary>everyday.json: what the features of §26 to §29 keep on this computer, and nowhere else.</summary>
public sealed class EverydayStore
{
    public sealed class Kept
    {
        public bool NoHandoff { get; set; }
        public bool NoSuggest { get; set; }
        public bool NoCare { get; set; }
        /// <summary>"Follow me" (§36.4), and the music with it. Off until switched on.</summary>
        public bool Follow { get; set; }
        public bool FollowMusic { get; set; }
        public HandoffManners Manners { get; set; } = new();
        public SuggestBook Book { get; set; } = new();
        public DateTime CareAt { get; set; }
        public string CareSaid { get; set; } = "";
        public DateTime FullSaidAt { get; set; }
    }

    readonly string _path;
    readonly object _gate = new();
    public EverydayStore(string dataDir)
    {
        _path = Path.Combine(dataDir, "everyday.json");
        try { Data = JsonSerializer.Deserialize<Kept>(File.ReadAllText(_path)) ?? new(); } catch { Data = new(); }
        (Data.Manners, Data.Book) = (Data.Manners ?? new(), Data.Book ?? new());
    }
    public Kept Data { get; }

    public void Change(Action<Kept> f)
    {
        lock (_gate)
        {
            f(Data);
            try
            {
                File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(Data));
                File.Move(_path + ".tmp", _path, true);
            }
            catch { /* it still holds until H.I.B closes */ }
        }
    }
    public T Read<T>(Func<Kept, T> f) { lock (_gate) return f(Data); }
}
