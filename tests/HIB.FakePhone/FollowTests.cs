using System.Text.Json;
using System.Text.Json.Nodes;
using HIB.Core.Everyday;
using HIB.Core.Link;
using HIB.Core.Music;
using HIB.Core.Space;

namespace HIB.FakePhone;

/// <summary>Follow me, and what this PC says when it is asked who sits or looks here (docs/SPACE.md §36.3, §36.4).</summary>
public class FollowTests
{
    static NearSaid Here(int sure, string by = "hands") => new(Near.Here, sure, by);

    [Fact]
    public void Only_its_own_hands_say_that_somebody_is_here()
    {
        Assert.Equal(Here(100), FollowRules.Here(3, false, false));
        foreach (var s in new[] { FollowRules.Here(10, false, false), FollowRules.Here(null, false, false), FollowRules.Here(3, true, false), FollowRules.Here(3, false, true) })
            Assert.Equal(new NearSaid(Near.Unknown, 0, ""), s); // long ago; can't be told; at the lock; another computer's mouse
        Assert.False(FollowRules.Gone(19, false, false));
        Assert.True(FollowRules.Gone(20, false, false));
        Assert.True(FollowRules.Gone(1, true, false));   // just locked
        Assert.False(FollowRules.Gone(500, false, true)); // his mouse is on another computer: he sits here
        Assert.False(FollowRules.Gone(null, false, false));
    }

    [Fact]
    public void He_is_where_it_is_surest_by_far()
    {
        static string? To(bool locked, params (string Id, NearSaid S)[] all) => FollowRules.To(all.ToDictionary(a => a.Id, a => a.S), locked);
        Assert.Equal("A", To(false, ("A", Here(100)), ("B", Here(60, "face"))));
        Assert.Null(To(false, ("A", Here(70, "face")), ("B", Here(60, "face"))));
        Assert.Equal("A", To(false, ("A", Here(70, "face")), ("B", new(Near.Room, 65, "phone")), ("C", new(Near.Away, 60, "phone"))));
        // The phone beside another computer may lie beside this one as well: that counts only once it is locked.
        Assert.Null(To(false, ("A", Here(60, "phone"))));
        Assert.Equal("A", To(true, ("A", Here(60, "phone"))));
        Assert.Null(To(true, ("A", Here(0, "phone"))));
        Assert.Null(To(true));
        var s = new StaysBest();
        Assert.Null(s.Take("A", 0));
        Assert.Null(s.Take("A", 1.4));
        Assert.Equal("A", s.Take("A", 1.5));
        Assert.Null(s.Take("B", 2)); // passing by
        Assert.Null(s.Take(null, 9));
    }

    [Fact]
    public void Reads_only_what_makes_sense()
    {
        static NearSaid? Read(string j) => NearSaid.Read(JsonDocument.Parse(j).RootElement);
        Assert.Equal(Here(60, "phone"), Read("""{"near":"here","sure":60,"by":"phone"}"""));
        Assert.Equal(100, Read("""{"near":"room","sure":4000}""")!.Value.Sure);
        Assert.Equal(0, Read("""{"near":"unknown","sure":80}""")!.Value.Sure);
        Assert.Null(Read("""{"near":"next door"}"""));
    }

    [Fact]
    public void A_page_may_come_along_again_but_once_a_minute_and_not_against_his_will()
    {
        var m = new HandoffManners();
        Assert.True(m.Offer("k", 1000));
        Assert.Null(m.Offer("k", 5000));
        Assert.True(m.Offer("k", 5000, follows: true));
        Assert.False(m.Offer("k", 5030, follows: true)); // it only stands in the window
        Assert.True(m.Offer("k", 5061, follows: true));
        for (var i = 0; i < 3; i++) m.Answered(false);
        Assert.False(m.Offer("k", 9000, follows: true));
    }

    // ---------------- two computers ----------------

    sealed class Two : IAsyncDisposable
    {
        public required TestHost A, B;
        public double Now = 1000, IdleA = 1, IdleB = 1000;
        public bool LockA, LockB;
        public readonly List<HandoffOffer> Offers = [];
        public readonly List<string> Opened = [];
        public int Looked;
        public string Page = "https://www.example.org/a/long?secret=1";

        public static async Task<Two> New(MusicOptions? musicA = null, MusicOptions? musicB = null)
        {
            Two t = null!;
            t = new Two { A = new(name: "Desk", space: RoamTests.FastSpace(), music: musicA), B = new(name: "Laptop", space: RoamTests.FastSpace(), music: musicB) };
            foreach (var h in new[] { t.A, t.B }) h.Core.SpaceEngine.SetSpaceKey(RoamTests.SpaceKey);
            t.A.Core.SpaceEngine.RememberPeer("Laptop", "Laptop", "windows", ["127.0.0.1"], t.B.Core.Link.Port);
            t.B.Core.SpaceEngine.RememberPeer("Desk", "Desk", "windows", ["127.0.0.1"], t.A.Core.Link.Port);
            Assert.True(await Eventually.TrueAsync(() => t.A.Core.SpaceEngine.Network.Get("Laptop")?.Hello is not null && t.B.Core.SpaceEngine.Network.Get("Desk")?.Hello is not null));
            foreach (var (h, a) in new[] { (t.A, true), (t.B, false) })
            {
                h.Core.Follow.Clock = () => t.Now;
                h.Core.Follow.Idle = () => a ? t.IdleA : t.IdleB;
                h.Core.Follow.Locked = h.Core.Handoff.Locked = () => a ? t.LockA : t.LockB;
                h.Core.Handoff.Watches = TimeSpan.FromMilliseconds(20);
            }
            t.A.Core.Handoff.Front = () => { t.Looked++; return Task.FromResult<(Uri, string, string)?>((new Uri(t.Page), "Example", "Edge")); };
            t.B.Core.Handoff.Offered += (o, loud) => { if (loud) lock (t.Offers) t.Offers.Add(o); };
            t.B.Core.Handoff.Open = u => { lock (t.Opened) t.Opened.Add(u); };
            return t;
        }
        public async Task On()
        {
            // The test turns the seconds itself.
            foreach (var h in new[] { A, B }) { h.Core.Everyday.Change(d => d.Follow = true); h.Core.SpaceEngine.Abilities.Tell(); }
            Assert.True(await Eventually.TrueAsync(() => A.Core.SpaceEngine.Abilities.Has("Laptop", "near") && B.Core.SpaceEngine.Abilities.Has("Desk", "near")));
        }
        public async Task Pass(double seconds)
        {
            for (var i = 0; i < seconds; i++) { Now++; IdleA++; IdleB++; await A.Core.Follow.TickAsync(); await B.Core.Follow.TickAsync(); await Task.Delay(15); }
        }
        public async ValueTask DisposeAsync() { await A.DisposeAsync(); await B.DisposeAsync(); }
    }

    [Fact]
    public async Task Walking_over_brings_the_page_along_after_a_yes()
    {
        await using var t = await Two.New();
        Assert.False(t.A.Core.Follow.On); // off until switched on
        Assert.DoesNotContain("near", t.A.Core.SpaceEngine.Abilities.Own);
        await t.On();
        await t.Pass(19);
        Assert.Equal(1, t.Looked); // one look in a pause, and nobody was asked yet
        t.IdleB = 0; // he sits down at the other one
        await t.Pass(6);
        Assert.True(await Eventually.TrueAsync(() => t.Offers.Count == 1));
        Assert.Equal(("example.org", "Desk", true), (t.Offers[0].What, t.Offers[0].From, t.Offers[0].Follows));
        Assert.Empty(t.Opened); // only the site's name went over
        await t.B.Core.Handoff.TakeAsync(t.Offers[0]);
        Assert.True(await Eventually.TrueAsync(() => t.Opened.Count == 1));
        Assert.Equal(t.Page, t.Opened[0]);
        await t.Pass(70);
        Assert.Single(t.Offers); // once; it doesn't run after him
        Assert.DoesNotContain(t.A.Core.LogLines.Concat(t.B.Core.LogLines), l => l.Contains("example.org"));
    }

    [Fact]
    public async Task Nobody_is_asked_while_he_sits_here_and_nothing_is_offered_where_nobody_is()
    {
        await using var t = await Two.New();
        await t.On();
        for (var i = 0; i < 4; i++) { await t.Pass(15); t.IdleA = 0; t.IdleB = 0; }
        Assert.Empty(t.Offers);
        t.IdleB = 1000;
        await t.Pass(60);
        Assert.Empty(t.Offers);
        // A page nobody else should know of is never offered.
        t.IdleA = 0;
        t.Page = "http://localhost:3000/";
        await t.Pass(22);
        t.IdleB = 0;
        await t.Pass(8);
        Assert.Empty(t.Offers);
    }

    [Fact]
    public async Task Locked_here_it_goes_at_once_and_locked_there_it_waits()
    {
        await using var t = await Two.New();
        await t.On();
        await t.Pass(6); // it saw what is in front in the pause before
        t.LockA = true;
        t.IdleB = 0;
        t.B.Core.Handoff.Locked = () => t.LockB || t.Now < 1011;
        await t.Pass(4);
        Assert.Empty(t.Offers); // the other one is still locked for the offer
        t.IdleB = 0;
        await t.Pass(3);
        Assert.True(await Eventually.TrueAsync(() => t.Offers.Count == 1));
    }

    [Fact]
    public async Task The_music_comes_too_if_that_is_wanted()
    {
        var (a, b) = (new FakeMusic(), new FakeMusic());
        var opened = new List<string>();
        MusicOptions O(FakeMusic m) => new() { Source = () => m, Sound = () => new FakeSound(), Watch = TimeSpan.FromSeconds(2), Patience = TimeSpan.FromSeconds(3), Answer = TimeSpan.FromSeconds(1), Open = u => { lock (opened) opened.Add(u); } };
        await using var t = await Two.New(O(a), O(b));
        a.Links["p1"] = MusicLink.Page(new Uri("https://www.youtube.com/watch?v=dQw4w9WgXcQ"))!;
        a.Play("p1", "Glass Morning", at: 74_000);
        await t.On();
        t.A.Core.Follow.WithMusic = true;
        await t.Pass(20);
        t.IdleB = 0;
        await t.Pass(6);
        Assert.True(await Eventually.TrueAsync(() => t.Offers.Count == 1));
        Assert.Null(t.A.Core.Music.Moving); // only after the yes
        await t.B.Core.Handoff.TakeAsync(t.Offers[0]);
        Assert.True(await Eventually.TrueAsync(() => t.A.Core.Music.Moving is { To: "Laptop" } or { State: "going" }));
    }

    [Fact]
    public async Task Says_what_it_knows_and_that_it_has_no_eye()
    {
        await using var t = await Two.New();
        var heard = new List<(string Type, JsonElement D)>();
        t.A.Core.Bus.Heard += (_, type, d) => { if (type is "nearIs" or "gazeIs") lock (heard) heard.Add((type, d.Clone())); };
        Assert.DoesNotContain("gaze", t.B.Core.SpaceEngine.Abilities.Own);
        await t.A.Core.Bus.SendAsync("Laptop", "gazeAsk", new JsonObject { ["id"] = "g1", ["ms"] = 900 });
        Assert.True(await Eventually.TrueAsync(() => heard.Count == 1));
        Assert.Equal(("g1", false, 0, "off"), (heard[0].D.Str("id"), heard[0].D.GetProperty("facing").GetBoolean(), heard[0].D.Int("sure"), heard[0].D.Str("why")));
        // Switched off it doesn't say who is here.
        await t.A.Core.Bus.SendAsync("Laptop", "nearAsk", new JsonObject { ["id"] = "n0", ["ms"] = 30000 });
        await Task.Delay(200);
        Assert.Single(heard);
        await t.On();
        t.IdleB = 1000;
        await t.A.Core.Bus.SendAsync("Laptop", "nearAsk", new JsonObject { ["id"] = "n1", ["ms"] = 30000 });
        Assert.True(await Eventually.TrueAsync(() => heard.Count == 2));
        Assert.Equal(("unknown", 0), (heard[1].D.Str("near"), heard[1].D.Int("sure")));
        t.IdleB = 0;
        await t.Pass(2);
        Assert.True(await Eventually.TrueAsync(() => heard.Count == 3));
        Assert.Equal(("here", 100, "hands"), (heard[2].D.Str("near"), heard[2].D.Int("sure"), heard[2].D.Str("by")));
        await t.Pass(12);
        Assert.True(await Eventually.TrueAsync(() => heard.Count == 4)); // the hand is gone again
        await t.A.Core.Bus.SendAsync("Laptop", "nearAsk", new JsonObject { ["id"] = "n1", ["ms"] = 0 });
        await Task.Delay(100);
        t.IdleB = 0;
        await t.Pass(2);
        Assert.Equal(4, heard.Count); // over
    }
}
