using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using HIB.Core.Assistant;
using HIB.Core.Roam;
using HIB.Services;
using HIB.ViewModels;

namespace HIB.FakePhone;

/// <summary>Everything H.I.B can do, for the assistant (docs/SPACE.md §37).</summary>
public class AbilityTests
{
    static async Task<JsonObject> Ask(DeskHarness h, string op, object fields, string owner = AssistantHost.Here)
    {
        var d = System.Text.Json.JsonSerializer.SerializeToElement(fields);
        var t = h.Host.Core.Assistant.Host.DoAsync(owner, "r1", op, d);
        await RoamUiTests.PumpUntil(() => t.IsCompleted, 8000);
        return await t;
    }
    static bool Ok(JsonObject o) => o["ok"]!.GetValue<bool>();
    static string S(JsonObject o, string k) => o[k]?.GetValue<string>() ?? "";

    [AvaloniaFact]
    public async Task Every_line_and_button_is_known_and_somebody_decided_what_it_may_do()
    {
        await using var h = await DeskHarness.StartAsync();
        var undecided = new List<string>();
        void Seen(string id) { if (!PcAbilities.Asks.ContainsKey(id)) undecided.Add(id); }
        foreach (var r in Area.All.SelectMany(a => h.Main.Catalog.Rows(a.Id)).Concat(h.Main.Catalog.Picture()).SelectMany(g => g.All).Where(r => r is not (PageRow or FoldRow))) Seen(r.Id);
        foreach (var id in new[] { DeskViewModel.Self }.Concat(h.Host.Core.Space.Devices.Select(d => d.Id)))
        {
            var page = new DevicePageViewModel(h.Main, h.Controller, id);
            foreach (var b in page.Everything().Where(b => b.Id is not ("mouse" or "back"))) Seen("press." + b.Id);
            if (page.IsSelf || page.IsPhone) continue;
            page.BuildSettings();
            foreach (var r in page.Rows.All.Concat(page.Settings[0].All).Where(r => r.Id is not ("monitor" or "arrange" or "log" or "anywhere" or "share2"))) Seen(r.Id);
        }
        Assert.True(undecided.Count == 0, "Decide in PcAbilities.Asks: " + string.Join(", ", undecided.Distinct()));

        var all = h.Main.Abilities.All();
        Assert.True(all.Count > 90, $"only {all.Count}");
        // Every switch that is shown has its ability, and every one says something.
        foreach (var r in Area.All.SelectMany(a => h.Main.Catalog.Rows(a.Id)).SelectMany(g => g.All).Where(r => r.IsShown && r is SwitchRow or ChoiceRow or SliderRow)) Assert.Contains(all, a => a.Id == "set_" + r.Id);
        foreach (var d in SettingsCatalog.Details) Assert.Contains(all, a => a.Id == "page_" + AbleLogic.Slug(d.Key));
        Assert.All(all, a => Assert.DoesNotContain('\n', AbleLogic.Line(a)));
        // What guards something is never plain.
        foreach (var id in new[] { "mayuse", "trusted", "asksend", "askdelete", "askcall", "askreach", "askother", "uninstall" }) Assert.Equal(AbleAsk.Never, PcAbilities.Asks[id]);
    }

    [AvaloniaTheory]
    [InlineData("quiet while gaming", "set_quietgames")]
    [InlineData("swich the monitr", "switch_monitor")]
    [InlineData("change which computer the display shows", "switch_monitor")]
    [InlineData("copy login codes", "set_codes")]
    [InlineData("rename this pc", "set_name")]
    [InlineData("keyboard shortcuts", "page_keys")]
    [InlineData("skip song", "phone_music")]
    public async Task What_people_say_finds_it(string said, string id)
    {
        await using var h = await DeskHarness.StartAsync();
        var found = AbleLogic.Find(said, h.Main.Abilities.All()).Select(a => a.Id).ToList();
        Assert.True(found.Take(3).Contains(id), $"{said}: {string.Join(", ", found)}");
    }

    [AvaloniaFact]
    public async Task It_does_things_asks_first_and_a_yes_counts_once()
    {
        await using var h = await DeskHarness.StartAsync();
        h.Host.Core.Settings.AssistantAllowed = true;
        var before = h.Main.Settings.SilentToasts;
        var r = await Ask(h, "ableDo", new { action = "set_silent", value = before ? "off" : "on" });
        Assert.True(Ok(r), r.ToJsonString());
        Assert.Equal(!before, h.Main.Settings.SilentToasts);
        Assert.False(Ok(await Ask(h, "ableDo", new { action = "set_silent", value = "maybe" })));

        // Opening this PC to the phone: asked whatever was allowed, once, for exactly that, and only by who asked.
        h.Host.Core.Remote.Allowed = false;
        r = await Ask(h, "ableDo", new { action = "set_remoteon", value = "on", yes = true });
        Assert.Equal("ask", S(r, "error"));
        Assert.True(r["always"]!.GetValue<bool>());
        Assert.False(h.Host.Core.Remote.Allowed);
        var sign = S(r, "sign");
        Assert.Equal("ask", S(await Ask(h, "ableDo", new { action = "set_codes", value = "on", yes = true, sign }), "error"));
        Assert.False(h.Host.Core.Remote.Allowed);
        r = await Ask(h, "ableDo", new { action = "set_remoteon", value = "on" });
        sign = S(r, "sign");
        Assert.Equal("ask", S(await Ask(h, "ableDo", new { action = "set_remoteon", value = "on", yes = true, sign }, "somebody else"), "error"));
        sign = S(await Ask(h, "ableDo", new { action = "set_remoteon", value = "on" }), "sign");
        Assert.True(Ok(await Ask(h, "ableDo", new { action = "set_remoteon", value = "on", yes = true, sign })));
        Assert.True(h.Host.Core.Remote.Allowed);
        h.Host.Core.Remote.Allowed = false;
        Assert.Equal("ask", S(await Ask(h, "ableDo", new { action = "set_remoteon", value = "on", yes = true, sign }), "error"));
        Assert.True(Ok(await Ask(h, "ableDo", new { action = "set_remoteon", value = "off" }))); // less open: just done
    }

    [AvaloniaFact]
    public async Task Its_own_permissions_are_the_users_alone_and_off_means_off()
    {
        await using var h = await DeskHarness.StartAsync();
        h.Host.Core.Settings.AssistantAllowed = true;
        var agent = h.Features!.Agent.Settings;
        var was = agent.Trusted;
        var r = await Ask(h, "ableDo", new { action = "set_trusted", value = was ? "off" : "on", yes = true });
        Assert.False(Ok(r));
        Assert.Contains("Only the user", S(r, "text"));
        Assert.Equal(was, agent.Trusted);
        Assert.Equal("s.assistant", h.Main.Place);
        Assert.False(Ok(await Ask(h, "ableDo", new { action = "do_uninstall" })));
        Assert.Contains("no action", S(await Ask(h, "ableDo", new { action = "make_coffee" }), "text"));
        h.Host.Core.Settings.AssistantAllowed = false;
        Assert.Equal("off", S(await Ask(h, "ableFind", new { words = "monitor" }), "error"));
    }

    [AvaloniaFact]
    public async Task The_shared_monitor_is_known_and_switched()
    {
        await using var h = await DeskHarness.StartAsync();
        h.Host.Core.Settings.AssistantAllowed = true;
        var a = h.Main.Abilities;
        Assert.Equal("", a.Host.Note);
        Assert.Contains("no monitor is shared", S(await Ask(h, "ableDo", new { action = "switch_monitor" }), "text"));
        var mac = h.Host.Core.Space.Devices.First(d => d.Name == DeskHarness.Mac).Id;
        SharedCopy Copy(string id, string name, bool self) => new(id, name, "S", default, 1, null, self);
        string shows = "me";
        var obeys = true;
        var asked = new List<string>();
        a.Monitors = () => [new SharedMonitorState("k", "ACME 27", [Copy("me", DeskHarness.Pc, true), Copy(mac, DeskHarness.Mac, false)], shows, null)];
        a.Switch = (_, to) => { asked.Add(to); if (obeys) shows = to; };
        a.SwitchWait = TimeSpan.FromSeconds(0.5);
        Assert.Contains("shared by this PC and " + DeskHarness.Mac, a.Host.Note);
        Assert.Contains("It shows this PC now", a.Host.Note);
        var r = await Ask(h, "ableDo", new { action = "switch_monitor" });
        Assert.True(Ok(r), r.ToJsonString());
        Assert.Equal([mac], asked);
        Assert.Contains($"shows {DeskHarness.Mac} now", S(r, "text"));
        Assert.Contains("already", S(await Ask(h, "ableDo", new { action = "switch_monitor", value = "the Mac" }), "text"));
        Assert.Contains("shows this PC now", S(await Ask(h, "ableDo", new { action = "switch_monitor", value = "this PC" }), "text"));
        Assert.Contains("No shared monitor", S(await Ask(h, "ableDo", new { action = "switch_monitor", value = "toaster" }), "text"));
        // It says so when nothing changed.
        obeys = false;
        r = await Ask(h, "ableDo", new { action = "switch_monitor", value = "mac" });
        Assert.False(Ok(r));
        Assert.Contains("still shows this PC", S(r, "text"));
        Assert.Contains("ACME 27", S(await Ask(h, "ableState", new { about = "" }), "text"));
    }
}
