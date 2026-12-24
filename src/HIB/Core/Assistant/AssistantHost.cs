// H.I.B "Your assistant is using this computer" (docs/SPACE.md §20): the one door through which an assistant looks at and
// uses this computer, whether it runs here or on the user's other computer (agentDo over the peer link). One run at a time,
// one op after the other; the person's own hands always come first, and Stop ends it at once.
// The log says which op and how it went, never what was on screen, typed or opened.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using HIB.Core.Act;
using HIB.Core.Link;
using HIB.Core.Roam;

namespace HIB.Core.Assistant;

public sealed class AssistantHost : IDisposable
{
    /// <summary>The owner of runs of the assistant on this computer itself.</summary>
    public const string Here = "";

    public const string LookFirst = "Look at the screen first.";
    public const string NoKey = "There is no such key.";
    public const string AdminApp = "That app runs as administrator, so Windows doesn't let H.I.B use it.";
    public const string OwnPermissions = "These are H.I.B's own permissions. Only the user may change them, with their own hand: Settings, Assistant.";
    public const string NoSupport = "The assistant can't use this computer.";

    readonly AssistantOptions _options;
    readonly Lazy<IAssistantPlatform> _platform;
    readonly Func<IDesktopControl> _control;
    readonly Func<bool> _allowed;
    readonly Func<DateTime> _clock;
    readonly object _gate = new();
    readonly AssistantRunGate _runs;
    readonly SemaphoreSlim _one = new(1, 1);
    readonly Timer _watch;
    AssistantPicture? _picture;
    IDisposable? _handsWatch;
    DateTime _handsAt = DateTime.MinValue;
    DateTime? _ownerGoneAt;
    IReadOnlyList<InstalledApp>? _installed;
    DateTime _installedAt;
    bool _disposed;

    public AssistantHost(AssistantOptions options, Func<IDesktopControl> control, Func<bool> allowed, Func<DateTime>? clock = null)
    {
        _options = options;
        _platform = new Lazy<IAssistantPlatform>(options.Platform);
        _control = control;
        _allowed = allowed;
        _clock = clock ?? (() => DateTime.UtcNow);
        _runs = new AssistantRunGate(options.Quiet);
        if (options.Files() is { } source)
        {
            Files = new AssistantFiles(source);
            Work = new AssistantWork(source, Files) { Photograph = Photograph };
        }
        _watch = new Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>The files here, for the assistant (§20.4); null where there are none to show.</summary>
    public AssistantFiles? Files { get; }
    /// <summary>Folders, documents and pictures here (§20.5).</summary>
    public AssistantWork? Work { get; }

    /// <summary>The display the user is working on, at its full size, or only the window in front.</summary>
    byte[]? Photograph(bool onlyWindow)
    {
        var platform = _platform.Value;
        if (!platform.IsAvailable) return null;
        var box = Front(Apps(platform))?.Windows.FirstOrDefault(w => w.Front)?.Box;
        if (AssistantDisplays.Pick(box, platform.Displays()) is not { } display) return null;
        var b = display.Bounds;
        var jpeg = platform.Capture(display, b.W, b.H);
        if (jpeg is not { Length: > 0 }) return null;
        if (!onlyWindow || box is not { } w) return jpeg;
        return HIB.Features.PhoneAgent.AgentPictures.Cut(jpeg, w.X - b.X, w.Y - b.Y, w.W, w.H) ?? jpeg;
    }

    /// <summary>Is that computer still linked? (Its run ends when it stays away.)</summary>
    public Func<string, bool> OwnerLinked { get; set; } = _ => true;

    /// <summary>
    /// H.I.B's window here shows the assistant's own switches, or a question it asks: no assistant, from here or from another computer,
    /// presses, types or drags in H.I.B's windows then. Set by the app; asked right before every press, from any thread.
    /// </summary>
    public Func<bool> ShowsPermissions { get; set; } = () => false;

    bool IsOffLimits(IAssistantPlatform platform, (int X, int Y)? point) => platform.IsOwn(point) && ShowsPermissions();

    /// <summary>A run is on: the pill shows.</summary>
    public bool IsActive { get { lock (_gate) return _runs.Current is not null; } }
    /// <summary>True while the run waits for someone's hands to be still.</summary>
    public bool IsPaused { get; private set; }

    public event Action? Changed;
    /// <summary>The person pressed Stop on the run with this owner and id.</summary>
    public event Action<string, string>? Stopped;
    public event Action<string>? Log;

    // ---------------- the person ----------------

    /// <summary>The Stop button, or the setting turned off: nothing more is done, and every later op says <c>stopped</c>.</summary>
    public void Stop()
    {
        (string Owner, string Run)? run;
        lock (_gate)
        {
            run = _runs.Current;
            foreach (var g in _gives) Cancel(g.Cts); // a file on its way stops too, also one that needed no run
            if (!_runs.Stop()) return;
        }
        Quieted();
        Log?.Invoke("[assistant] stopped here");
        Stopped?.Invoke(run!.Value.Owner, run.Value.Run);
    }

    /// <summary>Someone's own hand on this computer: its mouse or keyboard, or the user's other mouse or phone driving it.</summary>
    public void NoteHands()
    {
        lock (_gate)
        {
            _handsAt = _clock();
            _pointer = null;
        }
    }

    /// <summary>
    /// Is the pointer at this desktop pixel because the assistant put it there? The pill's Stop button doesn't get in the
    /// way of the assistant's own clicks (it isn't in the pictures the assistant sees).
    /// </summary>
    public bool PutPointerAt(int x, int y)
    {
        lock (_gate) return _pointer is { } p && Math.Abs(p.X - x) <= 2 && Math.Abs(p.Y - y) <= 2;
    }

    (int X, int Y)? _pointer;

    void MoveTo(IDesktopControl c, int x, int y)
    {
        lock (_gate) _pointer = (x, y);
        c.MouseMoveTo(x, y);
    }

    // ---------------- one op ----------------

    /// <summary>
    /// Does one op for a run (§20.1) and says how it went: <c>{"ok":true,…}</c> or <c>{"ok":false,"error":…}</c>. Never throws.
    /// </summary>
    public async Task<JsonObject> DoAsync(string owner, string run, string op, JsonElement d, CancellationToken ct = default)
    {
        JsonObject result;
        try
        {
            if (op == "end")
            {
                End(owner, run);
                result = Ok();
            }
            else if (AssistantAbilities.Ops.Contains(op)) result = await AbleAsync(owner, op, d).ConfigureAwait(false);
            else if (op is "files" or "give" or "openFile" or "showFile" or "copyFile" || AssistantWork.Ops.Contains(op)) result = await FilesAsync(owner, run, op, d, ct).ConfigureAwait(false);
            else
            {
                await _one.WaitAsync(ct).ConfigureAwait(false);
                try { result = await PerformAsync(owner, run, op, d).ConfigureAwait(false); }
                finally { _one.Release(); }
            }
        }
        catch (Exception) { result = No(AssistantError.Failed); }
        Log?.Invoke($"[assistant] {AssistantOps.ForLog(op)} {(result["ok"]!.GetValue<bool>() ? "ok" : result["error"]!.GetValue<string>())}");
        return result;
    }

    /// <summary>What H.I.B here can do (§37); null until its window is there.</summary>
    public AssistantAbilities? Abilities { get; set; }

    /// <summary>H.I.B's own things need no screen either.</summary>
    async Task<JsonObject> AbleAsync(string owner, string op, JsonElement d)
        => !_allowed() ? No(AssistantError.Off)
            : Abilities is not { } able ? No(AssistantError.Failed, NoSupport)
            : _platform.Value is { IsAvailable: true } p && p.IsLocked() ? No(AssistantError.Locked)
            : await able.DoAsync(owner, op, k => d.Str(k) ?? "", d.Bool("yes") == true).ConfigureAwait(false);

    /// <summary>Files need neither the screen nor the hands: no run, no pill, and nobody waits for a long one to arrive.</summary>
    async Task<JsonObject> FilesAsync(string owner, string run, string op, JsonElement d, CancellationToken ct)
        => !_allowed() ? No(AssistantError.Off)
            : Files is not { } files ? No(AssistantError.Failed, NoSupport)
            : _platform.Value.IsLocked() ? No(AssistantError.Locked)
            : op == "script" ? await UntilStopAsync(owner, run, t => Work!.DoAsync(op, d, t), ct).ConfigureAwait(false)
            : AssistantWork.Ops.Contains(op) ? await Work!.DoAsync(op, d, ct).ConfigureAwait(false)
            : op == "give" ? await UntilStopAsync(owner, run, t => files.DoAsync("give", d, t), ct).ConfigureAwait(false)
            : await files.DoAsync(op, d, ct).ConfigureAwait(false);

    /// <summary>Files on their way, and a script: each ends with its run (`end`), on Stop here, and when the computer that asked is gone.</summary>
    readonly List<(string Owner, string Run, CancellationTokenSource Cts)> _gives = [];

    async Task<JsonObject> UntilStopAsync(string owner, string run, Func<CancellationToken, Task<JsonObject>> work, CancellationToken gone)
    {
        // Not disposed: Stop may still hold it, and it owns no timer.
        var cts = CancellationTokenSource.CreateLinkedTokenSource(gone);
        var mine = (owner, run, cts);
        lock (_gate)
        {
            if (_disposed || _runs.WasStopped(owner, run)) return No(AssistantError.Stopped);
            _gives.Add(mine);
        }
        JsonObject Ended() => No(gone.IsCancellationRequested ? AssistantError.Away : AssistantError.Stopped);
        try
        {
            var r = await work(cts.Token).ConfigureAwait(false);
            return r["ok"]!.GetValue<bool>() || !cts.IsCancellationRequested ? r : Ended();
        }
        catch (OperationCanceledException) { return Ended(); }
        finally { lock (_gate) _gives.Remove(mine); }
    }

    /// <summary>Whoever waits for it goes on elsewhere, never inside our lock.</summary>
    static void Cancel(CancellationTokenSource cts) => _ = cts.CancelAsync();

    static JsonObject Ok() => new() { ["ok"] = true };

    static JsonObject No(string error, string? text = null)
    {
        var o = new JsonObject { ["ok"] = false, ["error"] = error };
        if (text is not null) o["text"] = text;
        return o;
    }

    async Task<JsonObject> PerformAsync(string owner, string run, string op, JsonElement d)
    {
        if (!_allowed()) return No(AssistantError.Off);
        if (run.Length is 0 or > 100) return No(AssistantError.Failed);
        var platform = _platform.Value;
        if (!platform.IsAvailable || !_control().IsAvailable) return No(AssistantError.Failed, NoSupport);
        var fresh = false;
        if (op == "begin")
        {
            if (Begin(owner, run, out fresh) is { } e) return No(e);
        }
        else if (Use(owner, run) is { } e) return No(e);
        if (platform.IsLocked())
        {
            if (fresh) End(owner, run); // nothing to use: no pill over a lock screen
            return No(AssistantError.Locked);
        }

        switch (op)
        {
            case "begin":
            case "apps":
            {
                var all = Apps(platform);
                var o = Ok();
                o["front"] = Front(all)?.Name ?? "";
                if (op == "begin") o["ink"] = 2; // it draws all of §37.2
                o["apps"] = new JsonArray(AssistantApps.Find(all, op == "begin" ? "" : d.Str("query")).Select(a => (JsonNode)new JsonObject
                {
                    ["name"] = a.Name, ["running"] = a.Running, ["front"] = a.Front,
                    ["windows"] = new JsonArray(AssistantApps.Titles(a).Select(t => (JsonNode)JsonValue.Create(t)!).ToArray()),
                }).ToArray());
                return o;
            }
            case "look": return await LookAsync(platform, d).ConfigureAwait(false);
            case "what": return await WhatAsync(platform, d).ConfigureAwait(false);
            case "show": return await ShowAsync(platform, d).ConfigureAwait(false);
            case "shown": // did the person press there?
            {
                var (pressed, there) = Ink?.State(d.Int("id") ?? 0) ?? (false, false);
                var o = Ok();
                (o["pressed"], o["there"]) = (pressed, there);
                return o;
            }
            case "open":
                return await HandsAsync(owner, run).ConfigureAwait(false) is { } busy ? No(busy) : await OpenAsync(platform, owner, run, d).ConfigureAwait(false);
            case "click":
            case "drag":
            case "scroll":
            case "type":
            case "press":
                if (await HandsAsync(owner, run).ConfigureAwait(false) is { } wait) return No(wait);
                Ink?.Hide();
                return await InputAsync(platform, owner, run, op, d).ConfigureAwait(false);
            default: return No(AssistantError.Failed);
        }
    }

    // ---------------- looking ----------------

    async Task<JsonObject> LookAsync(IAssistantPlatform platform, JsonElement d)
    {
        var all = Apps(platform);
        var front = Front(all);
        var window = front?.Windows.FirstOrDefault(w => w.Front);
        if (AssistantDisplays.Pick(window?.Box, platform.Displays()) is not { } display) return No(AssistantError.Failed);
        var (w, h) = AssistantDisplays.PictureSize(display.Bounds, d.Int("maxW"));
        var jpeg = platform.Capture(display, w, h);
        if (jpeg is not { Length: > 0 }) return No(platform.IsLocked() ? AssistantError.Locked : AssistantError.Failed);
        var picture = new AssistantPicture(display, w, h);
        lock (_gate) _picture = picture;
        var o = Ok();
        o["image"] = Convert.ToBase64String(jpeg);
        o["w"] = w;
        o["h"] = h;
        o["front"] = front?.Name ?? "";
        o["title"] = window is null ? "" : AssistantApps.Shorten(window.Title, 200);
        if (window is not null && AssistantElements.Lines(await platform.ElementsAsync(window, _options.ElementsLimit).ConfigureAwait(false), picture) is { } lines)
            o["elements"] = new JsonArray(lines.Select(l => (JsonNode)JsonValue.Create(l)!).ToArray());
        return o;
    }

    /// <summary>§25.2: draws on this screen; null where nothing can.</summary>
    public IAssistantInk? Ink { get; set; }

    /// <summary>§25.2: shows something here instead of doing it: around the real button there, when Windows knows it.</summary>
    async Task<JsonObject> ShowAsync(IAssistantPlatform platform, JsonElement d)
    {
        if (Ink is not { } ink) return No(AssistantError.Failed);
        var kind = InkRules.Kind(d.Str("kind"));
        if (kind == InkKind.Clear) { ink.Hide(); return Ok(); }
        AssistantPicture? picture;
        lock (_gate) picture = _picture;
        // Something written needs no look at the screen first.
        if (picture is null && kind is InkKind.Write or InkKind.Board or InkKind.Change && AssistantDisplays.Pick(null, platform.Displays()) is { } main) picture = new AssistantPicture(main, main.Bounds.W, main.Bounds.H);
        if (picture is null) return No(AssistantError.Failed, LookFirst);
        if (InkRules.Words(d.Str("says"), kind) is not { } says || kind == InkKind.Board && InkRules.Words(new InkSheet(says).Said.Replace('\n', ' '), InkKind.Write) is null) return No(AssistantError.Failed, "Nothing on the screen may ask for a password, a code or a card number. The user knows to type those alone.");
        double N(string k) => d.Double(k) is { } v && double.IsFinite(v) ? v : 0;
        bool Is(string k) => d.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
        var (scale, place, stays, tone) = (N("size") > 0 ? N("size") : 1, InkPlace.Of(d.Str("place")), Is("stay"), InkTones.Of(d.Str("color")));
        if (kind == InkKind.Board && new InkSheet(says).Parts.Count == 0) return No(AssistantError.Failed, "A board needs its lines: `Name = value | note`, `bars Name: A 1, B 2`, `[x] done`…");
        if (kind == InkKind.Sketch)
        {
            var lines = InkRules.Points(d.Str("points")).Select(l => (IReadOnlyList<(int X, int Y)>)l.Select(p => picture.ToDesktop(p.X, p.Y)).OfType<(int X, int Y)>().ToList()).Where(l => l.Count > 0).ToList();
            if (lines.Count == 0) return No(AssistantError.Failed, "A sketch needs its points: x,y x,y for each line, a semicolon between the lines.");
            var drawn = Ok();
            drawn["id"] = await ink.ShowAsync(new InkAsk(kind, says, false, null, null, null, null, picture.Display.Bounds) { Scale = scale, Stays = stays, Tone = tone, Lines = lines }).ConfigureAwait(false);
            return drawn;
        }
        if (kind == InkKind.Change)
        {
            var same = await ink.ShowAsync(new InkAsk(kind, says, false, null, null, null, null, picture.Display.Bounds) { Scale = scale, Place = place, Stays = stays, Tone = tone }).ConfigureAwait(false);
            if (same == 0) return No(AssistantError.Failed, "Nothing is drawn there now. Draw it again, at the size and place the user wants.");
            var changed = Ok();
            changed["id"] = same;
            return changed;
        }
        var at = N("x") + N("y") > 0 ? picture.ToDesktop(N("x"), N("y")) : null;
        PixelBoxed? named = null;
        var label = "";
        var paper = kind is InkKind.Write or InkKind.Board;
        AssistantWindow? under = null;
        if (!paper && d.Str("on") is { Length: > 0 } on && Front(Apps(platform))?.Windows.FirstOrDefault(w => w.Front) is { } front)
        {
            // The thing with those words on it, as the screen is now: a picture is only close.
            var all = (await platform.ElementsAsync(front, _options.ElementsLimit).ConfigureAwait(false)).Where(e => e.Name.Length > 0 && e.Box is { W: > 4, H: > 4 }).ToList();
            if (InkRules.Named(on, all.Select(e => (e.Name, e.Box.X + e.Box.W / 2.0, e.Box.Y + e.Box.H / 2.0)).ToList(), at is { } n ? (n.X, n.Y) : null) is { } i)
            {
                var r = all[i].Box;
                under = front;
                (named, at, label) = (new PixelBoxed(r.X, r.Y, r.W, r.H), (r.X + r.W / 2, r.Y + r.H / 2), AssistantApps.Shorten(all[i].Name, 80));
            }
        }
        if (at is null && !paper) return No(AssistantError.Failed, LookFirst);
        PixelBoxed? asked = null, thing = null;
        (int X, int Y)? from = null;
        if (at is { } a && (named is null || kind == InkKind.Arrow) && N("x2") + N("y2") > 0 && picture.ToDesktop(N("x2"), N("y2")) is { } b)
        {
            if (kind == InkKind.Arrow) from = b;
            else if (b.X > a.X + 4 && b.Y > a.Y + 4) { asked = new PixelBoxed(a.X, a.Y, b.X - a.X, b.Y - a.Y); at = ((a.X + b.X) / 2, (a.Y + b.Y) / 2); }
        }
        if (named is not null) thing = named;
        else if (!paper && at is { } p && (platform.WindowAt(p) ?? Front(Apps(platform))?.Windows.FirstOrDefault(w => w.Front)) is { } window)
        {
            under = window;
            var found = (await platform.ElementsAsync(window, _options.ElementsLimit).ConfigureAwait(false))
                .Where(e => e.Box is { W: > 4, H: > 4 } r && p.X >= r.X && p.X <= r.Right && p.Y >= r.Y && p.Y <= r.Bottom).OrderBy(e => (long)e.Box.W * e.Box.H).ToList();
            if (found.Count > 0) { var r = found[0].Box; (thing, label) = (new PixelBoxed(r.X, r.Y, r.W, r.H), AssistantApps.Shorten(found[0].Name, 80)); }
        }
        var o = Ok();
        // It stays on the thing when its window goes elsewhere.
        var follow = under is { } u && at is { } q ? platform.Follow(u, q) : null;
        o["id"] = await ink.ShowAsync(new InkAsk(kind, says, Is("wait") && !paper, at, asked, thing, from, picture.Display.Bounds) { Scale = scale, Place = place, Stays = stays, Tone = tone, Follow = follow }).ConfigureAwait(false);
        o["on"] = label;
        return o;
    }

    /// <summary>What a press there, or a key now, would land on (§20.4). Asked just before it, by the assistant's own check.</summary>
    async Task<JsonObject> WhatAsync(IAssistantPlatform platform, JsonElement d)
    {
        AssistantPicture? picture;
        lock (_gate) picture = _picture;
        bool Asked(string x, string y, out (int X, int Y)? point)
        {
            point = null;
            if (d.Double(x) is not { } px || d.Double(y) is not { } py) return true;
            point = picture?.ToDesktop(px, py);
            return point is not null;
        }
        if (!Asked("x", "y", out var from) || !Asked("x2", "y2", out var to)) return No(AssistantError.Failed, LookFirst);
        var o = Ok();
        async Task<bool> SayAsync((int X, int Y)? point, string app, string title, string label, string role)
        {
            var window = platform.WindowAt(point);
            var (words, search, kind) = await platform.UnderAsync(point, _options.UnderLimit).ConfigureAwait(false);
            o[app] = window is null ? "" : AssistantApps.Merge(_installed ?? [], [window]).FirstOrDefault(a => a.Running)?.Name ?? "";
            o[title] = window is null ? "" : AssistantApps.Shorten(window.Title, 200);
            o[label] = AssistantApps.Shorten(words, 200);
            if (kind.Length > 0) o[role] = kind;
            return search;
        }
        if (await SayAsync(from, "front", "title", "label", "role").ConfigureAwait(false)) o["search"] = true;
        if (to is not null) await SayAsync(to, "to", "toTitle", "toLabel", "toRole").ConfigureAwait(false); // where a drag ends
        return o;
    }

    IReadOnlyList<AssistantApp> Apps(IAssistantPlatform platform)
    {
        // The Start menu's list takes a moment and hardly ever changes.
        if (_installed is null || _clock() - _installedAt > TimeSpan.FromMinutes(2))
        {
            _installed = platform.Installed();
            _installedAt = _clock();
        }
        return AssistantApps.Merge(_installed, platform.Windows());
    }

    static AssistantApp? Front(IReadOnlyList<AssistantApp> all) => all.FirstOrDefault(a => a.Front);

    // ---------------- opening ----------------

    async Task<JsonObject> OpenAsync(IAssistantPlatform platform, string owner, string run, JsonElement d)
    {
        string? wanted = null;
        if (d.Str("url") is { Length: > 0 } url)
        {
            if (AssistantPages.Parse(url) is not { } page) return No(AssistantError.NotFound, "Only web pages can be opened, starting with http or https.");
            if (!platform.OpenPage(page)) return No(AssistantError.Failed);
        }
        else
        {
            if (AssistantApps.Match(d.Str("app"), Apps(platform)) is not { } app) return No(AssistantError.NotFound);
            wanted = app.Name;
            // Already open: its window comes to the front instead of a second copy.
            var done = app.Windows.Count > 0 && platform.Activate(app.Windows.FirstOrDefault(w => w.Front) ?? app.Windows[0])
                       || app.Installed is { } installed && platform.Launch(installed);
            if (!done) return No(AssistantError.Failed);
        }
        var until = _clock() + _options.OpenWait;
        await Task.Delay(_options.OpenSettle).ConfigureAwait(false);
        AssistantApp? front;
        while (true)
        {
            if (Use(owner, run) is { } e) return No(e);
            front = Front(Apps(platform));
            if (wanted is null || front?.Name == wanted || _clock() >= until) break;
            await Task.Delay(200).ConfigureAwait(false);
        }
        var o = Ok();
        o["front"] = front?.Name ?? "";
        return o;
    }

    // ---------------- mouse and keys ----------------

    async Task<JsonObject> InputAsync(IAssistantPlatform platform, string owner, string run, string op, JsonElement d)
    {
        var c = _control();
        AssistantPicture? picture;
        lock (_gate) picture = _picture;
        (int X, int Y)? At(string x, string y) => picture?.ToDesktop(d.Double(x) ?? double.NaN, d.Double(y) ?? double.NaN);
        switch (op)
        {
            case "click":
            {
                if (At("x", "y") is not { } p) return No(AssistantError.Failed, LookFirst);
                if (!platform.CanReach(p)) return No(AssistantError.Permission, AdminApp);
                if (IsOffLimits(platform, p)) return No(AssistantError.Failed, OwnPermissions);
                var button = d.Str("button") == "right" ? RoamButton.Right : RoamButton.Left;
                MoveTo(c, p.X, p.Y);
                await _options.Pause(60).ConfigureAwait(false);
                for (var i = 0; i < Math.Clamp(d.Int("count") ?? 1, 1, 2); i++)
                {
                    if (Use(owner, run) is { } e) return No(e);
                    if (i > 0 && IsOffLimits(platform, p)) return No(AssistantError.Failed, OwnPermissions); // the first click led there
                    c.MouseButton(button, true);
                    try { await _options.Pause(40).ConfigureAwait(false); }
                    finally { c.MouseButton(button, false); }
                    await _options.Pause(60).ConfigureAwait(false);
                }
                return Ok();
            }
            case "drag":
            {
                if (At("x1", "y1") is not { } a || At("x2", "y2") is not { } z) return No(AssistantError.Failed, LookFirst);
                if (!platform.CanReach(a) || !platform.CanReach(z)) return No(AssistantError.Permission, AdminApp);
                if (IsOffLimits(platform, a) || IsOffLimits(platform, z)) return No(AssistantError.Failed, OwnPermissions);
                MoveTo(c, a.X, a.Y);
                await _options.Pause(80).ConfigureAwait(false);
                if (Use(owner, run) is { } e) return No(e);
                c.MouseButton(RoamButton.Left, true);
                try
                {
                    await _options.Pause(120).ConfigureAwait(false);
                    const int steps = 12;
                    for (var i = 1; i <= steps; i++)
                    {
                        if (Use(owner, run) is { } stopped) return No(stopped);
                        MoveTo(c, a.X + (int)Math.Round((z.X - a.X) * i / (double)steps), a.Y + (int)Math.Round((z.Y - a.Y) * i / (double)steps));
                        await _options.Pause(18).ConfigureAwait(false);
                    }
                    await _options.Pause(120).ConfigureAwait(false);
                }
                finally { c.MouseButton(RoamButton.Left, false); }
                return Ok();
            }
            case "scroll":
            {
                if (At("x", "y") is not { } p) return No(AssistantError.Failed, LookFirst);
                if (!platform.CanReach(p)) return No(AssistantError.Permission, AdminApp);
                static double Lines(double? v) => v is { } n && double.IsFinite(n) ? Math.Clamp(n, -60, 60) : 0;
                double dx = Lines(d.Double("dx")), dy = Lines(d.Double("dy"));
                MoveTo(c, p.X, p.Y);
                await _options.Pause(50).ConfigureAwait(false);
                // IDesktopControl scrolls in the phone's pixels: 40 of them are one notch, positive is up and right.
                if (dx != 0 || dy != 0) c.Scroll(dx * PixelsPerLine, -dy * PixelsPerLine);
                return Ok();
            }
            case "type":
            {
                if (d.Str("text") is not { Length: > 0 and <= AssistantText.MaxChars } text) return No(AssistantError.Failed);
                if (!platform.CanReach(null)) return No(AssistantError.Permission, AdminApp);
                await _options.Pause(120).ConfigureAwait(false); // a click just before may still be moving the focus
                if (await platform.PasswordFocusedAsync(_options.PasswordLimit).ConfigureAwait(false) == true) return No(AssistantError.Secure);
                var moved = false;
                foreach (var piece in AssistantText.Pieces(text))
                {
                    if (await HandsAsync(owner, run).ConfigureAwait(false) is { } e) return No(e);
                    if (moved)
                    {
                        await _options.Pause(150).ConfigureAwait(false);
                        if (await platform.PasswordFocusedAsync(_options.PasswordLimit).ConfigureAwait(false) == true) return No(AssistantError.Secure);
                    }
                    if (IsOffLimits(platform, null)) return No(AssistantError.Failed, OwnPermissions); // what was typed before may have led there
                    c.Text(piece);
                    moved = AssistantText.MovesFocus(piece);
                    await _options.Pause(Math.Max(10, piece.Length * 3)).ConfigureAwait(false);
                }
                return Ok();
            }
            default: // press
            {
                if (AssistantKeys.Parse(d.Str("keys")) is not { } k) return No(AssistantError.Failed, NoKey);
                if (!platform.CanReach(null)) return No(AssistantError.Permission, AdminApp);
                if (IsOffLimits(platform, null)) return No(AssistantError.Failed, OwnPermissions);
                if (AssistantKeys.Types(k.Hold, k.Key) && await platform.PasswordFocusedAsync(_options.PasswordLimit).ConfigureAwait(false) == true)
                    return No(AssistantError.Secure);
                if (Use(owner, run) is { } e) return No(e);
                try
                {
                    foreach (var m in k.Hold) c.Key(m, true);
                    await _options.Pause(30).ConfigureAwait(false);
                    c.Key(k.Key, true);
                    await _options.Pause(30).ConfigureAwait(false);
                }
                finally
                {
                    c.Key(k.Key, false);
                    for (var i = k.Hold.Count - 1; i >= 0; i--) c.Key(k.Hold[i], false);
                }
                return Ok();
            }
        }
    }

    const double PixelsPerLine = 40;

    /// <summary>Someone is using this computer: wait for them, not the other way round. Null when it may go on.</summary>
    async Task<string?> HandsAsync(string owner, string run)
    {
        var until = _clock() + _options.HandsWait;
        try
        {
            while (true)
            {
                if (Use(owner, run) is { } e) return e;
                TimeSpan left;
                lock (_gate) left = _handsAt == DateTime.MinValue ? TimeSpan.Zero : _options.HandsStill - (_clock() - _handsAt);
                if (left <= TimeSpan.Zero) return null;
                if (_clock() >= until) return AssistantError.Busy;
                Pausing(true);
                await Task.Delay(left < TimeSpan.FromMilliseconds(200) ? left + TimeSpan.FromMilliseconds(5) : TimeSpan.FromMilliseconds(200)).ConfigureAwait(false);
            }
        }
        finally { Pausing(false); }
    }

    void Pausing(bool on)
    {
        if (IsPaused == on) return;
        IsPaused = on;
        Changed?.Invoke();
    }

    // ---------------- runs ----------------

    string? Begin(string owner, string run, out bool fresh)
    {
        fresh = false;
        lock (_gate)
        {
            if (_disposed) return AssistantError.Failed;
            var before = _runs.Current;
            if (_runs.Begin(owner, run, _clock()) is { } e) return e;
            if (before == (owner, run)) return null;
            fresh = true;
            _picture = null;
            _ownerGoneAt = null;
            _handsAt = DateTime.MinValue;
        }
        try { _handsWatch ??= _platform.Value.WatchHands(NoteHands); }
        catch (Exception ex) { Log?.Invoke("[assistant] can't watch the mouse: " + ex.GetType().Name); }
        _watch.Change(1000, 1000);
        Changed?.Invoke();
        return null;
    }

    string? Use(string owner, string run)
    {
        lock (_gate) return _runs.Use(owner, run, _clock());
    }

    void End(string owner, string run)
    {
        lock (_gate)
        {
            foreach (var g in _gives) if (g.Owner == owner && g.Run == run) Cancel(g.Cts);
            if (!_runs.End(owner, run)) return;
        }
        Quieted();
    }

    void Tick()
    {
        lock (_gate)
        {
            if (_runs.Current is not { } r) return;
            var now = _clock();
            if (OwnerLinked(r.Owner)) _ownerGoneAt = null;
            else _ownerGoneAt ??= now;
            var gone = _ownerGoneAt is { } since && now - since >= _options.OwnerAway;
            if (gone ? !_runs.End(r.Owner, r.Run) : !_runs.Expire(now)) return;
        }
        Quieted();
    }

    /// <summary>No run is on any more: nothing watches, the pill goes.</summary>
    void Quieted()
    {
        IDisposable? hands;
        lock (_gate)
        {
            if (_runs.Current is not null) return;
            _picture = null;
            _pointer = null;
            hands = _handsWatch;
            _handsWatch = null;
        }
        try { _watch.Change(Timeout.Infinite, Timeout.Infinite); } catch (ObjectDisposedException) { }
        try { hands?.Dispose(); } catch { }
        Changed?.Invoke();
    }

    public void Dispose()
    {
        lock (_gate) _disposed = true;
        Stop();
        _watch.Dispose();
        if (_platform.IsValueCreated) try { _platform.Value.Dispose(); } catch { }
    }
}
