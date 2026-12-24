// Everything H.I.B on this PC can do, as the assistant sees it (docs/SPACE.md §37). It is made from what is there already: every line of
// Settings (SettingsCatalog), every button and line of a device's page, and a few of its own below. A new line is in it by itself; what it
// may do without asking has to be decided in Asks, or AbilityTests fails, and until then the user is asked every time.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Avalonia.Threading;
using HIB.Core.Assistant;
using HIB.Core.Roam;
using HIB.Core.Space;
using HIB.ViewModels;

namespace HIB.Services;

public sealed class PcAbilities
{
    readonly MainViewModel _main;
    readonly AppController _app;

    public PcAbilities(MainViewModel main, AppController app)
    {
        (_main, _app) = (main, app);
        Monitors = () => app.Core.Roam.SharedMonitors;
        Switch = (monitor, to) => app.Core.Roam.SwitchMonitor(monitor, to);
        Host = new AssistantAbilities(All, State, Note, work => Dispatcher.UIThread.InvokeAsync(work));
    }

    public AssistantAbilities Host { get; }
    /// <summary>The monitors shared with another computer, and showing one on it. Tests give their own.</summary>
    internal Func<IReadOnlyList<SharedMonitorState>> Monitors { get; set; }
    internal Action<string, string> Switch { get; set; }
    internal TimeSpan SwitchWait { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>What each line may do without the user. Every line of Settings and of a device's page stands here.</summary>
    internal static readonly Dictionary<string, AbleAsk> Asks = Decide();
    static Dictionary<string, AbleAsk> Decide()
    {
        var d = new Dictionary<string, AbleAsk>();
        void Are(AbleAsk ask, string ids) { foreach (var id in ids.Split(' ')) d.Add(id, ask); }
        Are(AbleAsk.Plain, "login hidden keep flat handoff followme followmusic suggest care updates data screen autoadb cable whichcable find mdns fresh toasts silent quietgames seconds stacks codesback callpop hear tools mirror desktop "
                           + "closewindows snap camera sharp rate scale ontop place continue direct awake dark nosound clip clipimg downloads cloudfiles shelf arrange stay game follow back playhere both volume soundout bubble ring lock relay "
                           + "speed side wheel natural cmd");
        // The buttons of a device's page.
        Are(AbleAsk.Plain, "press.arrange press.received press.keys press.play press.file press.ring press.map press.again press.connect press.mirror press.desktop press.snap press.clip press.browse press.apps press.call "
                           + "press.camera press.sound press.closewindows press.wake press.here");
        Are(AbleAsk.Settings, "press.disconnect");
        // It opens this PC to others, or gives something out by itself.
        Are(AbleAsk.TurningOn, "remoteon codes links shared share share2");
        Are(AbleAsk.TurningOff, "together");
        Are(AbleAsk.Always, "forget name");
        Are(AbleAsk.Settings, "update disconnect off");
        // Only by the user's own hand.
        Are(AbleAsk.Never, "install uninstall mayuse trusted asksend askdelete askcall askreach askother anywhere");
        return d;
    }
    static AbleAsk AskOf(string id) => Asks.TryGetValue(id.Split(':')[0], out var a) ? a : AbleAsk.Always;

    // ---------------- the list ----------------

    /// <summary>All of it as it is now (UI thread).</summary>
    public IReadOnlyList<Able> All()
    {
        var list = Own().Concat(Music()).ToList();
        foreach (var a in Area.All)
            foreach (var r in _main.Catalog.Rows(a.Id).SelectMany(g => g.All).Concat(a.Id == AreaId.Screen ? _main.Catalog.Picture().SelectMany(g => g.All) : []).Where(r => r.IsShown))
            {
                if (Of(r, a.Title + " " + r.Words, a.Key) is { } able) list.Add(able);
            }
        list.AddRange(Pages());
        foreach (var (id, name) in Devices())
        {
            var page = new DevicePageViewModel(_main, _app, id);
            foreach (var b in page.Everything().Where(b => b.Id is not ("mouse" or "back"))) // move_mouse does those
                list.Add(new Able($"press_{AbleLogic.Slug(b.Id)}_{AbleLogic.Slug(name)}", $"{b.Label} ({name})")
                {
                    Words = "button device", Ask = AskOf("press." + b.Id),
                    Do = _ => { b.Run(); return SoonAsync(() => _main.Desk.Said(id) ?? "Done."); },
                });
            if (page.IsSelf || page.IsPhone) continue;
            page.BuildSettings();
            foreach (var r in page.Rows.All.Concat(page.Settings.FirstOrDefault()?.All ?? []).Where(r => r.IsShown && r.Id is not ("monitor" or "arrange" or "log" or "anywhere" or "share2")))
                if (Of(r, r.Words + " mouse keyboard", "device:" + id + "#settings", name) is { } able) list.Add(able);
        }
        return list.DistinctBy(a => a.Id).ToList();
    }

    IEnumerable<(string Id, string Name)> Devices()
    {
        yield return (DeskViewModel.Self, "This PC");
        foreach (var d in _app.Core.Space.Devices) yield return (d.Id, d.Name);
    }

    /// <summary>A line of a page. <paramref name="on"/>: the device it is about.</summary>
    Able? Of(Row r, string words, string place, string? on = null)
    {
        var ask = AskOf(r.Id);
        var end = AbleLogic.Slug(r.Id) + (on is null ? "" : "_on_" + AbleLogic.Slug(on));
        var title = r.Title + (on is null ? "" : $" ({on})");
        var hint = r.SaysNow();
        async Task<AbleDone> OpenPlace() { _app.ShowMainWindow(place); await Task.Yield(); return new("The page is open; they can do it there."); }
        Able Make(string id, AbleKind kind, Func<string?>? now, Action<AbleSaid> set, Func<string> says) => new(id + end, title)
        {
            Hint = hint, Words = words, Kind = kind, Ask = ask, Now = now, Missing = r.Waits,
            Do = ask == AbleAsk.Never ? _ => OpenPlace() : v => { set(v); r.Refresh(); return SoonAsync(says); },
        };
        return r switch
        {
            SwitchRow s => Make("set_", AbleKind.Switch, () => s.Get() ? "on" : "off", v => s.IsOn = v.On!.Value, () => $"{title}: {(s.Get() ? "on" : "off")}."),
            SliderRow s => Make("set_", AbleKind.Number, () => s.ValueText, v => s.Value = v.Number!.Value, () => $"{title}: {s.ValueText}.") with { Low = s.Low, High = s.High },
            ChoiceRow c => Make("set_", AbleKind.Choice, () => c.Get() is >= 0 and var i && i < c.Options.Count ? c.Options[i] : null, v => c.Index = c.Options.ToList().IndexOf(v.Text!), () => $"{title}: {(c.Get() is >= 0 and var i && i < c.Options.Count ? c.Options[i] : "not chosen")}.") with { Options = c.Options },
            TextRow t => Make("set_", AbleKind.Words, t.Get, v => { if (v.Text is { Length: > 0 } n) t.Set(n); }, () => $"{title}: {t.Get()}. {t.SaysNow()}") with { Takes = "the new words" },
            PressRow p when p.HasButton => Make("do_", AbleKind.None, null, _ => p.Run(), () => r.SaysNow() is { Length: > 0 } now ? now : "Done.") with { Title = $"{title} ({p.Label})", Ask = p.Danger ? AbleAsk.Never : ask, Do = p.Danger || ask == AbleAsk.Never ? _ => OpenPlace() : _ => { p.Run(); r.Refresh(); return SoonAsync(() => r.SaysNow() is { Length: > 0 } now ? now : "Done."); } },
            _ => null, // a page has its own line below
        };
    }

    /// <summary>What it says once it had a moment to happen.</summary>
    static async Task<AbleDone> SoonAsync(Func<string> says) { await Task.Delay(400); return new(says()); }

    IEnumerable<Able> Pages()
    {
        var rows = Area.All.SelectMany(a => _main.Catalog.Rows(a.Id).SelectMany(g => g.All)).OfType<PageRow>().Where(r => r.IsShown).DistinctBy(r => r.Page).ToDictionary(r => r.Page);
        var all = new List<(string Key, string Title, string Words)>
        {
            ("desk", "Desk", "devices home"), ("notifications", "Notifications", "messages today new"), ("apps", "Phone apps", "launcher applications"), ("files", "Files", "received sent folders"), ("agent", "Assistant", "talk ask ai"),
        };
        all.AddRange(Area.All.Select(a => (a.Key, a.Title + " in Settings", a.Hint)));
        all.AddRange(SettingsCatalog.Details.Select(d => (d.Key, d.Title, "")));
        all.AddRange(rows.Values.Where(r => all.All(x => x.Key != r.Page)).Select(r => (r.Page, r.Title, "")));
        return all.Select(p => new Able("page_" + AbleLogic.Slug(p.Key), "Open the page " + p.Title)
        {
            Words = p.Words + " show open settings page " + (rows.TryGetValue(p.Key, out var r) ? r.Words : ""), Hint = rows.TryGetValue(p.Key, out var l) ? l.SaysNow() : "",
            Do = _ => { _app.ShowMainWindow(p.Key); return Task.FromResult(new AbleDone("It's open in H.I.B on this PC.")); },
        });
    }

    // ---------------- its own ----------------

    IEnumerable<Able> Own()
    {
        yield return new("switch_monitor", "Show another computer on the monitor they share")
        {
            Words = "swap change input kvm hdmi which computer screen windows mac turn over", Kind = AbleKind.Words, Takes = "the computer's name, or empty for the other one",
            Now = () => Monitors() is [var m, ..] ? m.Shows is null ? "it doesn't say" : "shows " + Called(m, m.Shows) : null, Missing = () => Monitors().Count == 0 ? "no monitor is shared with another computer" : null, Do = v => SwitchAsync(v.Text ?? ""),
        };
        yield return new("move_mouse", "Move the mouse to another computer, or bring it back")
        {
            Words = "pointer cursor go jump control there here back", Kind = AbleKind.Words, Takes = "the computer's name, or back", Now = () => _app.Core.Roam.ControllingId is { } on ? "on " + (_app.Core.Space.Find(on)?.Name ?? on) : "on this PC",
            Do = v =>
            {
                var said = (v.Text ?? "").Trim();
                if (said.Length == 0 || said.ToLowerInvariant() is "back" or "here" or "this pc") { _app.Core.Roam.GoTo(null); return Task.FromResult(new AbleDone("The mouse is on this PC.")); }
                if (Computer(said) is not { } d) return Task.FromResult(new AbleDone($"No single computer is called that. There are: {string.Join(", ", _app.Core.Space.Devices.Where(x => !x.IsPhone).Select(x => x.Name))}.", false));
                return Task.FromResult(_app.Core.Roam.GoTo(d.Id) ? new AbleDone($"The mouse is on {d.Name} now.") : new AbleDone($"The mouse can't go to {d.Name} right now.", false));
            },
        };
    }

    IEnumerable<Able> Music()
    {
        string? Away() => _app.Core.Link.IsConnected ? null : "when the phone is connected";
        yield return new("phone_music", "The music on the phone")
        {
            Words = "song spotify youtube pause resume skip track media", Kind = AbleKind.Choice, Options = ["play or pause", "next", "previous", "mute or unmute"], Missing = Away,
            Now = () => _app.Core.Hub.NowPlaying is { Title.Length: > 0 } p ? $"“{p.Title}”, {(p.IsPlaying ? "playing" : "paused")}" : null,
            Do = async v =>
            {
                await (v.Text switch { "next" => _app.Core.Hub.MediaControlAsync("next"), "previous" => _app.Core.Hub.MediaControlAsync("previous"), "mute or unmute" => _app.Core.Hub.ToggleMuteAsync(), _ => _app.Core.Hub.MediaControlAsync("playPause") });
                return await SoonAsync(() => _app.Core.Hub.NowPlaying is { Title.Length: > 0 } p ? $"“{p.Title}” by {p.Artist}, {(p.IsPlaying ? "playing" : "paused")}." : "The phone was told.");
            },
        };
        yield return new("phone_volume", "How loud the phone is")
        {
            Words = "volume louder quieter sound", Kind = AbleKind.Number, Missing = Away, Now = () => $"{_main.Home.VolumeValue:0}%",
            Do = v => { _main.Home.VolumeValue = v.Number!.Value; return Task.FromResult(new AbleDone($"The phone's volume: {v.Number:0}%.")); },
        };
    }

    SpaceDevice? Computer(string said)
    {
        var all = _app.Core.Space.Devices.Where(d => !d.IsPhone).ToList();
        var exact = all.FirstOrDefault(d => d.Name.Equals(said, StringComparison.OrdinalIgnoreCase));
        var some = all.Where(d => d.Name.Contains(said, StringComparison.OrdinalIgnoreCase) || said.Trim().ToLowerInvariant() is "mac" or "macbook" or "the mac" && d.Kind != SpaceDeviceKind.Windows).ToList();
        return exact ?? (some.Count == 1 ? some[0] : null);
    }

    static string Called(SharedMonitorState m, string id) => m.Copy(id) is { } c ? c.IsSelf ? "this PC" : c.Name : id;

    async Task<AbleDone> SwitchAsync(string said)
    {
        said = said.Trim();
        var self = said.ToLowerInvariant() is "here" or "this pc" or "this computer";
        bool Is(SharedCopy c) => self ? c.IsSelf : c.Name.Contains(said, StringComparison.OrdinalIgnoreCase) || Computer(said) is { } d && SpaceIds.Same(d.Id, c.Computer);
        var m = Monitors().FirstOrDefault(m => said.Length == 0 || m.Copies.Any(Is));
        if (m is null) return new($"No shared monitor has “{said}”. There are: {string.Join("; ", Monitors().Select(x => string.Join(", ", x.Copies.Select(c => c.IsSelf ? "this PC" : c.Name))))}.", false);
        var name = m.Name.Length > 0 ? $"The monitor “{m.Name}”" : "The monitor";
        // Without a name: the one it doesn't show
        var to = said.Length > 0 ? m.Copies.First(Is) : m.Shows is { } s && m.Copy(s) is { IsSelf: false } ? m.Self! : m.Others.First();
        if (m.Shows is { } now && SpaceIds.Same(now, to.Computer)) return new($"{name} shows {Called(m, to.Computer)} already.");
        if (m.NeedsInput is { } unknown && SpaceIds.Same(unknown, to.Computer))
        {
            _app.ShowMainWindow("desk");
            _app.Room.Show();
            return new($"H.I.B doesn't know which input {Called(m, to.Computer)} uses on that monitor. The page to choose it is open; the user has to say which.", false);
        }
        Switch(m.Key, to.Computer);
        for (var end = DateTime.UtcNow + SwitchWait; DateTime.UtcNow < end;)
        {
            await Task.Delay(150);
            if (Monitors().FirstOrDefault(x => x.Key == m.Key) is { Shows: { } shows } && SpaceIds.Same(shows, to.Computer)) return new($"{name} shows {Called(m, to.Computer)} now.");
        }
        return Monitors().FirstOrDefault(x => x.Key == m.Key) is { Shows: { } still } after ? new($"{name} was asked to show {Called(m, to.Computer)}, but it didn't change: it still shows {Called(after, still)}.", false)
            : new($"{name} was asked to show {Called(m, to.Computer)}. It doesn't tell what it shows.");
    }

    // ---------------- how things are ----------------

    static string Shared(SharedMonitorState m)
        => $"{(m.Name.Length > 0 ? $"The monitor “{m.Name}”" : "The monitor")} is one screen shared by {string.Join(" and ", m.Copies.Select(c => c.IsSelf ? "this PC" : c.Name))}. {(m.Shows is { } s ? $"It shows {Called(m, s)} now." : "It doesn't say which one it shows.")}";

    string Note() => string.Join(" ", Monitors().Select(Shared));

    string State()
    {
        var l = new List<string> { $"This PC ({_app.Core.Space.ThisDeviceName}): here" };
        foreach (var d in _app.Core.Space.Devices) l.Add($"{d.Name} ({(d.IsPhone ? "phone" : d.Kind == SpaceDeviceKind.Windows ? "Windows PC" : "Mac")}): {(d.Online ? "connected" : "not connected")}{(d.Battery is { } b ? $", battery {b}%" : "")}");
        l.AddRange(Monitors().Select(Shared));
        if (_app.Core.Roam.ControllingId is { } on) l.Add($"The mouse is on {_app.Core.Space.Find(on)?.Name ?? on} now.");
        if (_app.Core.Hub.NowPlaying is { Title.Length: > 0 } p) l.Add($"Phone music: “{p.Title}” by {p.Artist}, {(p.IsPlaying ? "playing" : "paused")}");
        if (_app.Features is { } f)
        {
            l.Add(f.Adb.IsConnected ? "The phone's screen can be used here." : "The phone's screen isn't connected here; do_screen does that.");
            if (f.Audio.IsActive) l.Add("The phone's sound comes out of this PC.");
        }
        return string.Join("\n", l);
    }
}

static class RowWords
{
    /// <summary>The sentence under a line as it is now, or "".</summary>
    public static string SaysNow(this Row r) { try { return r.Says?.Invoke() ?? ""; } catch { return ""; } }
}
