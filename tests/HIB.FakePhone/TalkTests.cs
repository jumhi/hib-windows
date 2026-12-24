using System.Text.Json.Nodes;
using HIB.Features;
using HIB.Features.Abstractions;
using HIB.Features.Adb;
using HIB.Features.PhoneAgent;

namespace HIB.FakePhone;

/// <summary>A microphone that hears what a test says, ears that already know the words, and a voice nobody hears.</summary>
sealed class FakeMic : IMicrophone
{
    sealed class Open1(FakeMic m) : IDisposable { public void Dispose() { m.Took = null; m.Closed++; } }
    public Action<short[]>? Took;
    public Action? Gone;
    public int Opened, Closed;
    public bool IsThere { get; set; } = true;
    public bool IsOpen => Took is not null;
    public IDisposable? Open(Action<short[]> took, Action ended) { if (!IsThere) return null; (Took, Gone) = (took, ended); Opened++; return new Open1(this); }
    /// <summary>So loud for so long, in bits of a twentieth of a second.</summary>
    public void Hears(double level, double seconds)
    {
        for (var t = 0.0; t < seconds - 0.001 && Took is { } took; t += 0.05)
            took(Enumerable.Range(0, TalkSound.Rate / 20).Select(i => (short)(Math.Sin(i * 0.3) * level * Math.Sqrt(2) * 32767)).ToArray());
    }
    public void Says(double seconds) { Hears(0.12, seconds); Hears(0.002, TurnTaker.Pause.TotalSeconds + 0.1); }
}
sealed class FakeEars(params string[] words) : IEars
{
    int _next;
    public readonly List<int> Heard = [];
    public Exception? No;
    public Task<string> HearAsync(byte[] wav, CancellationToken ct) { Heard.Add(wav.Length); return No is { } x ? Task.FromException<string>(x) : Task.FromResult(_next < words.Length ? words[_next++] : ""); }
}
sealed class FakeMouth : IMouth
{
    public readonly List<string> Said = [];
    public TaskCompletionSource? Until;
    public Task SayAsync(string text, CancellationToken ct) { lock (Said) Said.Add(text); return Until?.Task ?? Task.CompletedTask; }
}

/// <summary>Conversations to go back to, taking turns, and leaving by itself.</summary>
[Collection(nameof(Alone))]
public class TalkTests
{
    static DateTime At(int d, int h, int m) => new(2026, 12, d, h, m, 0); // the 23rd is a Wednesday
    static TalkLine You(string s, DateTime t) => new(TalkWho.You, s, t);
    static TalkLine It(string s, DateTime t) => new(TalkWho.Answer, s, t);
    static PastTalk T(string id, params TalkLine[] lines) => new(id, lines) { Ai = "Test" };

    [Fact]
    public void The_newest_ten_are_kept_without_codes_and_passwords()
    {
        var all = Enumerable.Range(0, 14).Select(i => T("t" + i, You("ask " + i, At(1, 8, i)))).Append(T("empty", It("nobody asked", At(9, 8, 0)))).ToList();
        Assert.Equal(Enumerable.Range(4, 10).Reverse().Select(i => "t" + i), TalkRules.Keep(all).Select(t => t.Id));
        foreach (var s in new[] { "My password is hunter2", "Your code is 482913", "482 913 is not one but 482913 is the code", "Card 4111 1111 1111 1111" })
            Assert.Equal(TalkRules.NotKept, TalkRules.Kept(It(s, At(1, 1, 1))).Text);
        Assert.Equal("Meet at 10:30 in room 204", TalkRules.Kept(It("Meet at 10:30 in room 204", At(1, 1, 1))).Text);
        Assert.Equal(TalkRules.Longest, TalkRules.Kept(It(new string('x', 5000), At(1, 1, 1))).Text.Length);
    }

    [Theory]
    [InlineData("Hey Alfred, can you please find the budget?", "Find the budget?")]
    [InlineData("please  open\nmy calendar.", "Open my calendar")]
    [InlineData("ok", "Ok")]
    [InlineData("Write to everybody in the group that we meet half an hour later tomorrow", "Write to everybody in the group that we…")]
    [InlineData("افتح التقويم", "افتح التقويم")]
    public void Is_called_what_was_wanted(string said, string title) => Assert.Equal(title, TalkRules.Title(T("x", You(said, At(1, 1, 1)))));

    [Fact]
    public void Says_the_day_as_people_do()
    {
        var now = At(23, 9, 0);
        Assert.Equal(["Today", "Yesterday", "Monday", "3 December"], new[] { At(23, 1, 0), At(22, 23, 59), At(21, 8, 0), At(3, 8, 0) }.Select(d => TalkRules.Day(d, now)));
    }

    [Fact]
    public void The_model_is_told_little_and_only_what_belongs_there()
    {
        var t = T("a", [.. Enumerable.Range(0, 9).SelectMany(i => new[] { You($"ask {i} " + new string('a', 300), At(23, 8, i)), It($"end {i} " + new string('b', 300), At(23, 8, i)) })]);
        var s = TalkRules.Summary(t);
        Assert.True(s.Length <= 1100 && s.Contains("It began with: ask 0") && s.Contains("ask 8") && !s.Contains("ask 3 "), s);
        // It goes on; or it was gone back to; or it's the one before.
        Assert.Contains("GOES ON", TalkRules.Carry([t], "a", false, "Test", At(23, 8, 20)));
        Assert.Contains("GOES ON", TalkRules.Carry([t], "a", true, "Other", At(30, 8, 20)));
        Assert.Contains("BEFORE THIS ONE", TalkRules.Carry([t], null, false, "Test", At(24, 8, 0)));
        Assert.Equal("", TalkRules.Carry([t], null, false, "Test", At(26, 8, 0)));
        Assert.Equal("", TalkRules.Carry([t], null, false, "Other", At(23, 9, 0)));
        // What was asked just now isn't something finished.
        Assert.Equal("", TalkRules.Carry([T("b", You("only asked", At(23, 8, 0)))], "b", true, "Test", At(23, 8, 0)));
    }

    [Fact]
    public void The_book_lives_in_a_file_and_begins_a_new_one_after_a_pause()
    {
        var path = Path.Combine(Path.GetTempPath(), "hib-talks-" + Guid.NewGuid(), "talks.json");
        var now = At(23, 8, 0);
        var b = new Talks(path, () => now);
        var a = b.Ask("Find the budget", "Test");
        b.Answer(a, "It is on your desktop.", false);
        now = now.AddMinutes(20);
        Assert.Equal(a, b.Ask("Send it to Ali", "Test"));
        b.Answer(a, "The phone is off.", true);
        now = now.AddMinutes(31);
        var c = b.Ask("What time is it in Tokyo?", "Test");
        Assert.NotEqual(a, c);
        // Something it does by itself has its own, and the open one stays open.
        var own = b.Ask("Show my calendar", "Test", apart: true);
        b.Answer(own, "Two meetings.", false);
        Assert.Equal(c, b.Current!.Id);
        b.GoOn(a);
        now = now.AddDays(3);
        Assert.Equal(a, b.Ask("And now?", "Test")); // gone back to: it goes on however long ago it was

        var again = new Talks(path, () => now);
        Assert.Null(again.Current);
        Assert.Equal(3, again.Past.Count);
        Assert.Equal([TalkWho.You, TalkWho.Answer, TalkWho.You, TalkWho.Problem, TalkWho.You], again.Past[0].Lines.Select(l => l.Who));
        b.Forget(a);
        Assert.Null(b.Current);
        b.Answer(a, "late", false); // it was deleted while it worked
        Assert.Equal(2, new Talks(path).Past.Count);
        b.ForgetAll();
        Assert.Empty(new Talks(path).Past);
        File.WriteAllText(path, "{ broken");
        Assert.Empty(new Talks(path).Past);
    }

    [Fact]
    public void What_it_remembers_can_be_put_right_in_its_place()
    {
        var h = new AssistantHabits(new InMemorySettingsStore());
        foreach (var n in new[] { "My car is blue", "Sara is my sister", "I like tea" }) h.Remember(n);
        Assert.Null(h.Correct("Sara is my sister", "Sara is  my cousin"));
        Assert.Equal(["My car is blue", "Sara is my cousin", "I like tea"], h.Notes);
        Assert.NotNull(h.Correct("I like tea", "my password is tea"));
        Assert.Equal("I like tea", h.Notes[2]);
        Assert.Null(h.Correct("I like tea", "my car is BLUE")); // now it is there already
        Assert.Equal(["My car is blue", "Sara is my cousin"], h.Notes);
        h.ForgetAll();
        Assert.Empty(h.Notes);
    }

    static List<TurnTaker.Heard> Hear(TurnTaker t, params (double Level, double Seconds)[] parts)
        => parts.SelectMany(p => Enumerable.Range(0, (int)Math.Round(p.Seconds / 0.05)).Select(_ => t.Take(p.Level, 0.05))).ToList();

    [Fact]
    public void Waits_until_one_has_finished()
    {
        var t = new TurnTaker();
        Assert.DoesNotContain(TurnTaker.Heard.Began, Hear(t, (0.002, 3)));
        // A breath in the middle of a sentence isn't its end.
        var h = Hear(t, (0.1, 1), (0.003, 1.3), (0.1, 1));
        Assert.Equal(1, h.Count(x => x == TurnTaker.Heard.Began));
        Assert.DoesNotContain(TurnTaker.Heard.Ended, h);
        Assert.Equal(1, Hear(t, (0.003, 1.7)).Count(x => x == TurnTaker.Heard.Ended));
        // A door that slams isn't speech.
        Assert.DoesNotContain(TurnTaker.Heard.Ended, Hear(new TurnTaker(), (0.002, 1), (0.3, 0.2), (0.002, 3)));
        // Beside a loud fan it hears the voice, and that it stopped.
        var fan = Hear(new TurnTaker(), (0.02, 12), (0.15, 1.5), (0.02, 2));
        Assert.Equal(1, fan.Skip(200).Count(x => x == TurnTaker.Heard.Ended));
        // Nobody talks for more than a minute at once.
        Assert.Contains(TurnTaker.Heard.Ended, Hear(new TurnTaker(), (0.002, 1), (0.2, 61)));
    }

    [Fact]
    public void Leaves_when_nobody_talks_and_counts_the_last_seconds()
    {
        Assert.Null(Leaving.In(20, 14.9));
        Assert.Equal(5, Leaving.In(20, 15));
        Assert.Equal(1, Leaving.In(20, 19.5));
        Assert.Equal(0, Leaving.In(20, 20));
        Assert.Null(Leaving.In(0, 9999));
        Assert.Contains(Leaving.Usual, Leaving.Choices);
    }

    [Fact]
    public void The_sound_is_a_small_wav_and_only_words_come_back()
    {
        var w = TalkSound.Wav([new short[1600], new short[800]]);
        Assert.Equal(44 + 4800, w.Length);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(w, 0, 4));
        Assert.Equal(16000, BitConverter.ToInt32(w, 24));
        Assert.Equal(4800, BitConverter.ToInt32(w, 40));
        static JsonObject Says(string s) => new() { ["candidates"] = new JsonArray(new JsonObject { ["content"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = s }) } }) };
        Assert.Equal("Open my calendar.", GeminiEars.Text(Says(" Open my calendar.\n")));
        Assert.Equal("", GeminiEars.Text(Says("[silence]")));
        Assert.Equal("", GeminiEars.Text([]));
        Assert.Equal("audio/wav", (string?)GeminiEars.Body([1, 2])["contents"]![0]!["parts"]![1]!["inlineData"]!["mimeType"]);
        Assert.True(TalkSession.IsGoodbye("That's all."));
        Assert.True(TalkSession.IsGoodbye("Stop"));
        Assert.False(TalkSession.IsGoodbye("Stop the music"));
    }

    // ---------------- all of it together ----------------

    sealed class Room
    {
        public required PhoneAgentController Agent;
        public required AskRelayTests.Model Model;
        public required TalkSession Talk;
        public FakeMic Mic = new();
        public FakeMouth Mouth = new();
        public double Now;
    }
    static Room New(FakeEars? ears, params (string, object)[] turns)
    {
        HibFeatures.UiDispatcher = null;
        var model = new AskRelayTests.Model(turns);
        var store = new InMemorySettingsStore();
        var keys = new ApiKeyStore(Path.Combine(Path.GetTempPath(), "hib-talk-" + Guid.NewGuid()));
        keys.Save("made-up-key-for-tests", PhoneAgentProvider.Gemini);
        var a = new PhoneAgentController(new AdbService(new AdbLocator(), store), null, store, keys) { Computers = new AskRelayTests.OnlyHere(), ClientFactory = (_, _) => model, SettleDelay = TimeSpan.Zero };
        Room r = null!;
        return r = new Room { Agent = a, Model = model, Talk = new TalkSession(a, () => r.Mic, () => ears, () => r.Mouth, () => r.Now) };
    }
    static async Task Until(Func<bool> f) { for (var i = 0; i < 400 && !f(); i++) await Task.Delay(10); Assert.True(f()); }

    [Fact]
    public async Task One_talks_it_does_it_says_so_and_listens_again()
    {
        var ears = new FakeEars("Find the budget", "Send it to Ali", "that's all");
        var r = New(ears, ("done", new { summary = "It is on your desktop." }), ("ask_user", new { question = "Which Ali?" }));
        r.Talk.Start();
        Assert.True(r.Talk.IsOn && r.Mic.IsOpen);
        r.Mic.Hears(0.002, 0.5);
        r.Mic.Says(1);
        await Until(() => r.Mic.Opened == 2); // closed while it thinks and speaks, so it never hears itself
        Assert.Equal(["It is on your desktop."], r.Mouth.Said);
        Assert.Equal(TalkPhase.Listening, r.Talk.Phase);
        Assert.InRange(ears.Heard[0], 44 + (int)(2.9 * 32000), 44 + (int)(3.3 * 32000)); // the first sound is in it
        r.Mic.Says(1);
        await Until(() => r.Mouth.Said.Count == 2 && r.Mic.IsOpen);
        Assert.Equal("Which Ali?", r.Mouth.Said[1]);
        Assert.Contains("GOES ON", r.Model.Intro);
        r.Mic.Says(1); // "that's all"
        await Until(() => !r.Talk.IsOn);
        Assert.False(r.Mic.IsOpen);
        r.Agent.Stop();
    }

    [Fact]
    public async Task Leaves_by_itself_and_counts_down_but_not_while_it_is_muted()
    {
        var r = New(new FakeEars());
        r.Talk.Start();
        r.Now = 16;
        await Until(() => r.Talk.LeavesIn == 4);
        r.Talk.Stay();
        await Until(() => r.Talk.LeavesIn is null);
        r.Talk.IsMuted = true;
        Assert.False(r.Mic.IsOpen); // closed, not only ignored
        r.Now = 200;
        await Task.Delay(400);
        Assert.True(r.Talk.IsOn);
        r.Talk.IsMuted = false;
        Assert.True(r.Mic.IsOpen);
        r.Now = 221;
        await Until(() => !r.Talk.IsOn);
        Assert.False(r.Mic.IsOpen);
        Assert.Null(r.Talk.Problem);
    }

    [Fact]
    public async Task Muted_in_the_middle_of_a_sentence_it_waits_and_listens_again()
    {
        var r = New(new FakeEars("the whole of it"));
        r.Talk.Start();
        r.Mic.Hears(0.002, 0.5);
        r.Mic.Hears(0.12, 0.5);
        Assert.Equal(TalkPhase.Hearing, r.Talk.Phase);
        r.Talk.IsMuted = true;
        Assert.Equal((TalkPhase.Listening, false), (r.Talk.Phase, r.Mic.IsOpen));
        r.Now = 595; // muted it waits longer, but not for ever
        await Until(() => r.Talk.LeavesIn is not null);
        r.Talk.IsMuted = false;
        Assert.True(r.Mic.IsOpen);
        r.Mic.Hears(0.002, 0.5);
        r.Mic.Says(1); // only what is said now, nothing of before
        await Until(() => r.Talk.Phase != TalkPhase.Listening && r.Talk.Phase != TalkPhase.Hearing || r.Mic.Opened > 2);
        r.Talk.IsMuted = true;
        r.Now = 2000;
        await Until(() => !r.Talk.IsOn);
        r.Agent.Stop();
    }

    [Fact]
    public async Task Says_why_it_cannot()
    {
        var r = New(null);
        r.Talk.Start();
        Assert.False(r.Talk.IsOn);
        Assert.Contains("key", r.Talk.Problem);
        r = New(new FakeEars() { No = new HttpRequestException("x") });
        r.Mic.IsThere = false;
        r.Talk.Start();
        Assert.False(r.Talk.IsOn);
        Assert.Contains("microphone", r.Talk.Problem);
        r.Mic.IsThere = true;
        r.Talk.Start();
        Assert.Null(r.Talk.Problem);
        r.Mic.Hears(0.002, 0.3);
        r.Mic.Says(1);
        await Until(() => r.Talk.Problem is not null && r.Mic.IsOpen); // it didn't get through: it goes on listening
        Assert.DoesNotContain("x", r.Talk.Problem!.Split(' '));
        r.Mic.Gone!();
        Assert.False(r.Talk.IsOn);
    }

    [Fact]
    public async Task Nobody_is_listened_to_while_the_computer_is_locked()
    {
        var r = New(new FakeEars());
        var locked = false;
        var mic = new FakeMic();
        var t = new TalkSession(r.Agent, () => mic, () => new FakeEars(), () => null) { Locked = () => locked };
        t.Start();
        Assert.True(mic.IsOpen);
        locked = true;
        await Until(() => !t.IsOn);
        Assert.False(mic.IsOpen);
    }
}
