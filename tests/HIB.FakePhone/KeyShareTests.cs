using HIB.Core.Assistant;
using HIB.Features.Abstractions;
using HIB.Features.PhoneAgent;

namespace HIB.FakePhone;

/// <summary>One AI key for all of the user's devices (docs/SPACE.md §24). Every key here is made up.</summary>
public class KeyShareTests
{
    const string Key = "AIzaMadeUpKeyForTests000000000000000000", Other = "AIzaAnotherMadeUpKey0000000000000000000";
    static readonly string M = KeyShareRules.Mark(Key), O = KeyShareRules.Mark(Other);

    [Fact]
    public void Who_is_given_a_key_and_from_whom_it_is_taken_back()
    {
        KeyHeld none = default, own = new(KeyHas.Own), mine = new(KeyHas.Shared, "Mac", M), old = new(KeyHas.Shared, "Mac", O), theirs = new(KeyHas.Shared, "PC", O);
        Assert.Equal(KeyStep.Give, KeyShareRules.Step("Mac", M, true, none));
        Assert.Equal(KeyStep.Nothing, KeyShareRules.Step("Mac", null, true, none));
        Assert.Equal(KeyStep.Nothing, KeyShareRules.Step("Mac", M, false, none));
        Assert.Equal(KeyStep.Nothing, KeyShareRules.Step("Mac", M, true, own));
        Assert.Equal(KeyStep.Nothing, KeyShareRules.Step("Mac", M, false, own));
        Assert.Equal(KeyStep.Nothing, KeyShareRules.Step("Mac", M, true, mine));
        Assert.Equal(KeyStep.Give, KeyShareRules.Step("Mac", M, true, old));
        Assert.Equal(KeyStep.Take, KeyShareRules.Step("Mac", null, true, mine));
        Assert.Equal(KeyStep.Take, KeyShareRules.Step("Mac", M, false, mine));
        Assert.Equal(KeyStep.Nothing, KeyShareRules.Step("Mac", M, true, theirs));
        Assert.True(KeyShareRules.Accepts("Mac", none) && KeyShareRules.Accepts("Mac", mine));
        Assert.False(KeyShareRules.Accepts("Mac", own) || KeyShareRules.Accepts("Mac", theirs) || KeyShareRules.Accepts("", none));
        Assert.True(KeyShareRules.On(true, null, false) && KeyShareRules.On(true, true, true));
        Assert.False(KeyShareRules.On(true, null, true) || KeyShareRules.On(false, true, false) || KeyShareRules.On(true, false, false));
        Assert.Equal(12, M.Length);
        Assert.True(KeyShareRules.Plausible(Key));
        Assert.False(KeyShareRules.Plausible("short") || KeyShareRules.Plausible("two words that are long enough"));
    }

    sealed class Setup : IAsyncDisposable
    {
        public readonly TestHost Host;
        public readonly ApiKeyStore Keys;
        public readonly InMemorySettingsStore Store = new();
        public readonly KeyShare Share;
        public readonly List<string> Lines = [];
        public RawMac Mac = null!;

        Setup(bool managed)
        {
            Host = new TestHost(name: "Desk PC", space: RoamTests.FastSpace());
            Host.Core.SpaceEngine.SetSpaceKey(RoamTests.SpaceKey);
            Keys = new ApiKeyStore(Path.Combine(Host.Root, "keys"));
            Share = new KeyShare(Host.Core.Bus, () => "Desk PC", Keys, Store, () => managed);
            Share.Log += l => { lock (Lines) Lines.Add(l); };
        }

        public static async Task<Setup> New(bool managed = false)
        {
            var s = new Setup(managed);
            s.Mac = await RawMac.DialAsync(s.Host.Core.Link.Port, RoamTests.SpaceKey);
            Assert.True(await Eventually.TrueAsync(() => s.Mac.Of("aiKeyState").Count == 1));
            return s;
        }

        public string Has(int n) => Mac.Of("aiKeyState")[n].GetProperty("keys").GetProperty("gemini").GetProperty("has").GetString()!;
        public static object State(string has, string? from = null, string? mark = null, bool managed = false)
            => new { v = 1, managed, keys = new { gemini = new { has, from, mark } } };
        public async ValueTask DisposeAsync() { Share.Dispose(); await Mac.DisposeAsync(); await Host.DisposeAsync(); }
    }

    [Fact]
    public async Task A_key_from_another_device_works_here_and_goes_when_it_is_taken_back()
    {
        await using var s = await Setup.New();
        Assert.Equal("none", s.Has(0));
        await s.Mac.SendAsync("aiKeyGive", new { provider = "gemini", key = Key, from = "A Mac" });
        Assert.True(await Eventually.TrueAsync(() => s.Mac.Of("aiKeyState").Count == 2));
        Assert.Equal("shared", s.Has(1));
        Assert.Equal(Key, s.Keys.Load(PhoneAgentProvider.Gemini));
        Assert.Equal("A Mac", s.Share.From(PhoneAgentProvider.Gemini));
        // It never says the key, neither back nor in the log, and never passes a copy on.
        Assert.DoesNotContain(s.Mac.Of("aiKeyState"), e => e.GetRawText().Contains(Key));
        Assert.DoesNotContain(s.Lines, l => l.Contains(Key));
        s.Share.All = true;
        await s.Mac.SendAsync("aiKeyState", Setup.State("none"));
        await Task.Delay(300);
        Assert.Empty(s.Mac.Of("aiKeyGive"));

        await s.Mac.SendAsync("aiKeyTake", new { provider = "gemini" });
        Assert.True(await Eventually.TrueAsync(() => s.Mac.Of("aiKeyState").Count == 3));
        Assert.Equal("none", s.Has(2));
        Assert.Null(s.Keys.Load(PhoneAgentProvider.Gemini));
    }

    [Fact]
    public async Task An_own_key_is_never_replaced_or_taken()
    {
        await using var s = await Setup.New();
        s.Keys.Save(Other, PhoneAgentProvider.Gemini);
        s.Share.Typed(PhoneAgentProvider.Gemini);
        await s.Mac.SendAsync("aiKeyGive", new { provider = "gemini", key = Key, from = "A Mac" });
        await s.Mac.SendAsync("aiKeyTake", new { provider = "gemini" });
        Assert.True(await Eventually.TrueAsync(() => s.Mac.Of("aiKeyState").Count == 3));
        await Task.Delay(200);
        Assert.Equal(Other, s.Keys.Load(PhoneAgentProvider.Gemini));
        Assert.Equal("own", s.Has(2));
    }

    [Fact]
    public async Task The_key_typed_in_here_goes_to_the_others_once_that_is_switched_on()
    {
        await using var s = await Setup.New();
        s.Keys.Save(Key, PhoneAgentProvider.Gemini);
        s.Share.Typed(PhoneAgentProvider.Gemini);
        await s.Mac.SendAsync("aiKeyState", Setup.State("none"));
        Assert.True(await Eventually.TrueAsync(() => s.Share.Of("A Mac") is not null));
        Assert.Empty(s.Mac.Of("aiKeyGive"));
        s.Share.All = true;
        Assert.True(await Eventually.TrueAsync(() => s.Mac.Of("aiKeyGive").Count == 1));
        Assert.Equal(Key, s.Mac.Of("aiKeyGive")[0].GetProperty("key").GetString());
        // It says it couldn't keep it: not again and again.
        await s.Mac.SendAsync("aiKeyState", Setup.State("none"));
        await Task.Delay(300);
        Assert.Single(s.Mac.Of("aiKeyGive"));
        // Switched off for it: taken back.
        await s.Mac.SendAsync("aiKeyState", Setup.State("shared", "Desk PC", M));
        Assert.True(await Eventually.TrueAsync(() => s.Share.Of("A Mac")!.Of("gemini").Has == KeyHas.Shared));
        s.Share.Set("A Mac", false);
        Assert.True(await Eventually.TrueAsync(() => s.Mac.Of("aiKeyTake").Count == 1));
        Assert.DoesNotContain(s.Lines, l => l.Contains(Key));
    }

    [Fact]
    public async Task A_managed_computer_gets_nothing_by_itself()
    {
        await using var s = await Setup.New(managed: true);
        Assert.True(s.Mac.Of("aiKeyState")[0].GetProperty("managed").GetBoolean());
        s.Keys.Save(Key, PhoneAgentProvider.Gemini);
        s.Share.All = true;
        await s.Mac.SendAsync("aiKeyState", Setup.State("none", managed: true));
        Assert.True(await Eventually.TrueAsync(() => s.Share.Of("A Mac") is not null));
        await Task.Delay(300);
        Assert.Empty(s.Mac.Of("aiKeyGive"));
        s.Share.Set("A Mac", true);
        Assert.True(await Eventually.TrueAsync(() => s.Mac.Of("aiKeyGive").Count == 1));
    }
}
