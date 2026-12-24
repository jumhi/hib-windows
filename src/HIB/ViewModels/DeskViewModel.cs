// H.I.B Desk: which devices stand on it, from what they say about themselves (SPACE.md §21), and the words above them.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HIB.Core.Look;
using HIB.Core.Roam;
using HIB.Core.Space;
using HIB.Desk;
using HIB.Services;

namespace HIB.ViewModels;

/// <summary>What stands above a device on the desk. Pressing it goes to the device.</summary>
public sealed partial class DeskLabel(DeskViewModel owner, string thing, string device) : ObservableObject
{
    public string Thing => thing;
    public string Device => device;
    [ObservableProperty] public partial string Name { get; set; } = "";
    /// <summary>"Your phone, 76%", "Away since yesterday" or what's going on right now.</summary>
    [ObservableProperty] public partial string Line { get; set; } = "";
    [ObservableProperty] public partial bool IsOn { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    /// <summary>On a monitor two computers share: "Show MacBook".</summary>
    [ObservableProperty] public partial string? Switch { get; set; }
    public bool HasSwitch => Switch is not null;
    public bool HasLine => Line.Length > 0;
    public string Spoken => HasLine ? $"{Name}. {Line}. Open its page" : $"{Name}. Open its page";
    internal Action? SwitchRun;
    partial void OnSwitchChanged(string? value) => OnPropertyChanged(nameof(HasSwitch));
    partial void OnLineChanged(string value) { OnPropertyChanged(nameof(HasLine)); OnPropertyChanged(nameof(Spoken)); }
    partial void OnNameChanged(string value) => OnPropertyChanged(nameof(Spoken));
    [RelayCommand] void Open() => owner.Open(device);
    [RelayCommand] void Flip() => SwitchRun?.Invoke();
}

public sealed partial class DeskViewModel : ObservableObject
{
    public const string Self = "self";
    /// <summary>A computer not seen for this long isn't on the desk; it comes back by itself.</summary>
    public static readonly TimeSpan Forgotten = TimeSpan.FromDays(21);

    readonly AppController _app;
    readonly Action<string> _go;
    readonly Dictionary<string, (byte[] From, DeskPicture? Picture)> _pictures = new();
    readonly Dictionary<string, (string Text, bool Busy, DateTime Until)> _said = new();
    bool _asked;

    public DeskViewModel(AppController app, Action<string> go)
    {
        (_app, _go) = (app, go);
        app.Core.Space.Changed += Later;
        app.Core.Roam.Changed += Later;
        app.Core.Roam.RoomChanged += Later;
        app.Core.Roam.MonitorStateChanged += Later;
        app.Core.Link.DeviceUpdated += (_, _) => Later();
        app.Core.Link.ConnectionChanged += (_, _) => Later();
        app.Core.SpaceEngine.OwnLookChanged += Later;
        app.Desk.Changed += Later;
        app.Core.Wake.Changed += Later;
        app.Core.Files.Received += f => Ui.Post(() => Arrived(f));
        app.Core.Style.Changed += (_, _) => Later();
        app.Core.Hub.NowPlayingChanged += _ => Later();
        app.Core.Music.Changed += Later;
        app.Core.Hub.NotificationPosted += n => Ui.Post(() => Message(n));
        app.Core.Hub.CallChanged += c => Ui.Post(() => Ring(c is { IsRinging: true, IsIncoming: true }));
        app.Core.Link.ConnectionChanged += (_, on) => Ui.Post(() => { if (on) _since = DateTime.UtcNow; else Ring(false); });
        app.DeskSends += (from, to) => Ui.Post(() => Sent?.Invoke(from, to));
        app.DeskSays += (device, text, busy) => Ui.Post(() => Say(device, text, busy));
        // What was taken off the desk before the look was shared.
        foreach (var (id, _) in app.Desk.Off)
        {
            if (!app.Core.Style.All.ContainsKey(StyleRules.Hide(id))) app.Core.Style.Set(StyleRules.Hide(id), true);
            app.Desk.BringBack(id);
        }
        Refresh();
    }

    public IReadOnlyList<DeskThing> Things { get; private set; } = [];
    /// <summary>Also those that were taken off the desk.</summary>
    public IReadOnlyList<DeskThing> All { get; private set; } = [];
    public ObservableCollection<DeskLabel> Labels { get; } = new();
    /// <summary>Another list of things to draw.</summary>
    public event Action? ThingsChanged;
    /// <summary>Something goes from one device to another.</summary>
    public event Action<string, string>? Sent;
    /// <summary>Something happened at a device, and it acts: how, and what got there (§32.6).</summary>
    public event Action<string, string, DeskPicture?>? Acted;

    [ObservableProperty] public partial bool IsAlone { get; set; }

    public void Open(string device) => _go("device:" + device);

    void Later()
    {
        if (_asked) return;
        _asked = true;
        Dispatcher.UIThread.Post(() => { _asked = false; Refresh(); }, DispatcherPriority.Background);
    }

    void Arrived(HIB.Core.Phone.ReceivedFile f)
    {
        var from = f.From is { Length: > 0 } name ? _app.Core.Space.Devices.FirstOrDefault(d => d.Name == name || d.Id == name)?.Id : null;
        Sent?.Invoke(from ?? SpaceIds.Phone, Self);
        // Read beside: a picture can be large.
        var picture = f.Path;
        _ = Task.Run(() => PictureOf(picture)).ContinueWith(t => Ui.Post(() => React(Self, Acts.File, t.Result)), TaskScheduler.Default);
    }

    // ---------------- how the devices act (§32.6) ----------------

    DateTime _since = DateTime.MinValue, _lastMessage = DateTime.MinValue;
    DispatcherTimer? _rings;
    int _ringsLeft;

    /// <summary>The device as the shared look knows it: this PC has its name there.</summary>
    string Key(string device) => device == Self ? _app.Core.Space.ThisDeviceName : device;
    /// <summary>What pressing this device does.</summary>
    public string Press(string? device) => device is null ? "forward" : _app.Core.Style.Act(Acts.Press, Key(device));

    void React(string device, string what, DeskPicture? came = null) => Acted?.Invoke(device, _app.Core.Style.Act(what, Key(device)), came);

    /// <summary>It was just chosen: the device shows it.</summary>
    public void Rehearse(string device, string how)
    {
        if (how is "breathe" or "dim" or "none" or "still") Later(); else Acted?.Invoke(device, how, how == "catch" ? Sign("txt") : null);
    }

    void Message(HIB.Core.Phone.PhoneNotification n)
    {
        // What lay on the phone already comes in one burst when it connects.
        if (n.Ongoing || DateTime.UtcNow - _since < TimeSpan.FromSeconds(4) || DateTime.UtcNow - _lastMessage < TimeSpan.FromSeconds(1.5)) return;
        _lastMessage = DateTime.UtcNow;
        React(SpaceIds.Phone, Acts.Message);
        // This PC shows it too.
        if (_app.Core.Settings.NotificationToasts && (!n.IsSilent || _app.Core.Settings.SilentToasts)) React(Self, Acts.Message);
    }

    /// <summary>For as long as it rings, at most twenty times.</summary>
    void Ring(bool on)
    {
        _rings?.Stop();
        _rings = null;
        if (!on) return;
        React(SpaceIds.Phone, Acts.Call);
        _ringsLeft = 19;
        _rings = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
        _rings.Tick += (_, _) => { if (_ringsLeft-- > 0) React(SpaceIds.Phone, Acts.Call); else Ring(false); };
        _rings.Start();
    }

    DeskMood Mood(string device, bool plays, int? battery, bool charging)
    {
        var how = plays ? _app.Core.Style.Act(Acts.Music, Key(device)) : "none";
        // A battery that's nearly empty is more important than a song.
        if (battery is { } b and >= 0 and <= 15 && !charging && _app.Core.Style.Act(Acts.Low, Key(device)) is var low && low != "none") how = low;
        return how switch { "breathe" => DeskMood.Breathe, "dim" => DeskMood.Dim, "glow" => DeskMood.Glow, _ => DeskMood.None };
    }

    /// <summary>The picture itself, else a sign for its kind.</summary>
    static DeskPicture PictureOf(string path)
    {
        try
        {
            if (new System.IO.FileInfo(path) is { Exists: true, Length: > 0 and < 60_000_000 } && System.IO.Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".bmp" && DeskPicture.From(System.IO.File.ReadAllBytes(path), 900) is { } p) return p;
        }
        catch { /* the sign, then */ }
        return Sign(System.IO.Path.GetExtension(path).TrimStart('.'));
    }

    public static DeskPicture Sign(string kind) => DeskPicture.Make(640, 640, (c, r) =>
    {
        using var back = new SkiaSharp.SKPaint { Shader = SkiaSharp.SKShader.CreateLinearGradient(new(0, 0), new(r.Width, r.Height), [new(0xFF123A8C), new(0xFF0B1B4A)], SkiaSharp.SKShaderTileMode.Clamp) };
        c.DrawRect(r, back);
        using var sheet = new SkiaSharp.SKPath();
        sheet.MoveTo(215, 140); sheet.LineTo(370, 140); sheet.LineTo(455, 225); sheet.LineTo(455, 500); sheet.LineTo(215, 500); sheet.Close();
        using var fill = new SkiaSharp.SKPaint { Color = new(0xFFE9F2FF), IsAntialias = true, PathEffect = SkiaSharp.SKPathEffect.CreateCorner(26) };
        c.DrawPath(sheet, fill);
        using var line = new SkiaSharp.SKPaint { Color = new(0xFF4287FF), IsAntialias = true, StrokeWidth = 17, StrokeCap = SkiaSharp.SKStrokeCap.Round };
        var rows = kind.ToLowerInvariant() is "mp3" or "m4a" or "wav" or "flac" or "ogg" ? new[] { 45f, 110, 70, 130 } : [150f, 150, 150, 90];
        for (var i = 0; i < 4; i++) c.DrawLine(260, 285 + i * 50, 260 + rows[i], 285 + i * 50, line);
    });

    /// <summary>A line above a device for a few seconds (as long as <paramref name="busy"/>).</summary>
    public void Say(string device, string text, bool busy)
    {
        if (!busy && _said.TryGetValue(device, out var s) && s.Busy && !text.StartsWith("Couldn")) React(device, Acts.File, Sign(""));
        _said[device] = (text, busy, DateTime.UtcNow + (busy ? TimeSpan.FromMinutes(10) : TimeSpan.FromSeconds(6)));
        Refresh();
        if (!busy) DispatcherTimer.RunOnce(Refresh, TimeSpan.FromSeconds(6.2));
    }

    public string? Said(string device) => _said.TryGetValue(device, out var s) && s.Until > DateTime.UtcNow ? s.Text : null;

    /// <summary>The computers and phones that belong on the desk.</summary>
    public static bool Belongs(SpaceDevice d, DateTimeOffset now) => d.Online || d.IsPhone || d.LastSeen is not { } seen || now - seen < Forgotten;

    DeskPicture? Picture(string id, byte[]? jpeg)
    {
        if (jpeg is null) { _pictures.Remove(id); return null; }
        if (_pictures.TryGetValue(id, out var had) && ReferenceEquals(had.From, jpeg)) return had.Picture;
        var p = DeskPicture.From(jpeg, 1280);
        _pictures[id] = (jpeg, p);
        return p;
    }

    public void Refresh()
    {
        var core = _app.Core;
        var space = core.Space;
        var room = core.Roam.Room;
        var store = _app.Desk;
        var things = new List<DeskThing>();
        var words = new List<(string Thing, string Device, string Name, string Line, bool On, string? Switch, Action? Run)>();
        var style = core.Style;
        double? At(string computer) => room.Layout is { } l && l.Groups.Count > 1 ? room.Groups.FirstOrDefault(g => SpaceIds.Same(g.Computer, computer))?.X : null;

        // This PC: its own monitors where they stand, and its case or laptop.
        var own = core.SpaceEngine.OwnLook;
        var screens = core.Aim.Screens.Count > 0 ? core.Aim.Screens : _app.Screens.Current().Select(s => s.Info).ToList();
        var shared = core.Roam.SharedMonitors;
        var wall = Picture(Self, own?.Wall);
        var me = At(room.Self);
        var laptop = own?.Kind is "laptop" or "tablet" || own?.Kind is null && screens.Any(s => s.BuiltIn);
        var mine = space.ThisDeviceName;
        var selfLine = Said(Self) ?? (core.Roam.ControlledById is { } by ? $"{NameOf(by)} is moving its mouse" : core.Roam.ControllingId is { } to ? $"Your mouse is on {NameOf(to)}" : "This PC");
        string NameOf(string id) => space.Find(id)?.Name ?? id;
        var main = screens.FirstOrDefault(s => s.Primary) ?? screens.FirstOrDefault();
        if (laptop)
        {
            things.Add(new(Self, Self, DeskBody.Computer(own ?? new DeviceLook { Kind = "laptop" }, false)) { On = true, Hub = true, Order = me, Picture = wall });
            words.Add((Self, Self, mine, selfLine, true, null, null));
        }
        var outside = screens.Where(s => !(laptop && s.BuiltIn)).OrderBy(s => s.X).ToList();
        if (!laptop && outside.Count == 0) outside = [new HIB.Core.Phone.DisplayScreen("", "", true, 0, 0, 1920, 1080) { PxW = 1920, PxH = 1080 }]; // not known yet: it still has one
        foreach (var s in outside)
        {
            var isMain = !laptop && (s == main || outside.Count == 1);
            var look = new LookMonitor(s.Name, s.PxW, s.PxH, s.MmW, s.MmH, s.BuiltIn, s.Primary);
            var share = s.Monitor is null ? null : shared.FirstOrDefault(m => m.Self?.Screen == s.Id);
            var id = isMain ? Self : "screen:" + s.Id;
            var shows = share?.Shows is { } w && share.Copy(w) is { IsSelf: false } other ? other : null;
            var picture = shows is null ? wall : Picture(shows.Computer, space.Find(shows.Computer)?.Look?.Wall);
            things.Add(new(id, Self, DeskBody.Monitor(look)) { On = true, Hub = isMain, Order = (me ?? 0) + s.X / 1000 * 260, Picture = picture });
            string? press = null;
            Action? run = null;
            if (share is not null)
            {
                var next = shows is not null ? share.Self : share.Others.FirstOrDefault();
                if (next is not null) (press, run) = (next.IsSelf ? "Show this PC" : $"Show {next.Name}", () => core.Roam.SwitchMonitor(share.Key, next.Computer));
            }
            if (isMain) words.Add((id, Self, mine, selfLine, true, press, run));
            else if (share is not null) words.Add((id, Self, s.Name, share.Shows is null ? "Shared monitor" : $"Shows {(shows is null ? "this PC" : shows.Name)}", true, press, run));
        }
        if (!laptop) things.Add(new("case", Self, DeskBody.Computer(own ?? new DeviceLook { Kind = "desktop" }, false)) { On = true, Hub = false, Order = things.Where(t => t.Device == Self).Max(t => t.Order ?? 0) + 0.01 });

        foreach (var d in space.Devices.Where(d => Belongs(d, DateTimeOffset.Now)))
        {
            var look = d.Look;
            DeskBody body;
            if (d.IsPhone)
            {
                body = DeskBody.Phone(look, d.Model, d.Name, store.Paint(d.Id));
                things.Add(new(d.Id, d.Id, body) { On = d.Online, Picture = Picture(d.Id, d.Id == SpaceIds.Phone ? core.Link.Device?.Wallpaper ?? look?.Wall : look?.Wall) });
            }
            else
            {
                body = DeskBody.Computer(look, d.Kind == SpaceDeviceKind.Mac, d.Model);
                // A case says little: a computer without a screen of its own shows as the biggest monitor that's only its own.
                if (!body.HasGlass && look is not null)
                {
                    var owned = look.Monitors.Where(m => shared.All(s => s.Copy(d.Id) is null || !string.Equals(s.Name, m.Name, StringComparison.OrdinalIgnoreCase))).OrderByDescending(m => m.MmW > 0 ? m.MmW : m.W / 4.0).FirstOrDefault();
                    if (owned is not null) body = DeskBody.Monitor(owned);
                }
                things.Add(new(d.Id, d.Id, body) { On = d.Online, Order = At(d.Id), Picture = body.HasGlass ? Picture(d.Id, look?.Wall) : null });
            }
            words.Add((d.Id, d.Id, d.Name, Said(d.Id) ?? StateLine(d), d.Online, !d.Online && core.Wake.CanAsk(d.Id) && !core.Wake.IsWaking(d.Id) ? "Wake" : null, () => _ = _app.WakeAsync(d.Id)));
        }

        IsAlone = things.All(t => t.Device == Self);
        // Where a person put it, and what lasts there.
        var plays = core.Music.Plays(SpaceIds.Phone) || core.Hub.NowPlaying is { IsPlaying: true } && core.Link.IsConnected;
        var battery = HIB.Core.Act.SystemStats.Battery();
        DeskThing Stands(DeskThing t)
        {
            var place = t.Id.StartsWith("screen:") && shared.FirstOrDefault(m => m.Self?.Screen == t.Id["screen:".Length..]) is { } m ? "monitor:" + m.Key : Key(t.Device);
            var phone = t.Device == SpaceIds.Phone;
            return t with
            {
                Place = place, At = style.Stand(place),
                Mood = !t.On ? DeskMood.None : phone ? Mood(t.Device, plays, core.Link.Device?.BatteryLevel, core.Link.Device?.IsCharging ?? false)
                    : t.Device == Self ? Mood(Self, Plays(Self), battery.Level, battery.Charging) : Mood(t.Device, Plays(t.Device), null, false),
            };
        }
        for (var i = Labels.Count - 1; i >= 0; i--) if (words.All(w => w.Thing != Labels[i].Thing || w.Device != Labels[i].Device)) Labels.RemoveAt(i);
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            var l = Labels.FirstOrDefault(x => x.Thing == w.Thing);
            if (l is null) Labels.Insert(Math.Min(i, Labels.Count), l = new DeskLabel(this, w.Thing, w.Device));
            (l.Name, l.Line, l.IsOn, l.Switch, l.SwitchRun) = (w.Name, w.Line, w.On, w.Switch, w.Run);
            l.IsBusy = _said.TryGetValue(w.Device, out var s) && s.Busy && s.Until > DateTime.UtcNow;
        }
        All = things;
        things = things.Select(t => Stands(t)).Where(t => !style.Hidden(t.Place)).ToList();
        // Everything put away: what this is happening on is there all the same.
        if (things.Count == 0) things.Add(new(Self, Self, laptop ? DeskBody.Computer(own ?? new DeviceLook { Kind = "laptop" }, false) : DeskBody.Monitor(null)) { On = true, Hub = true, Picture = wall });
        for (var i = Labels.Count - 1; i >= 0; i--) if (things.All(t => t.Id != Labels[i].Thing)) Labels.RemoveAt(i);
        if (things.SequenceEqual(Things)) return;
        Things = things;
        ThingsChanged?.Invoke();
    }

    /// <summary>What plays on a computer (§34); set by whoever knows.</summary>
    public Func<string, bool> Plays { get; set; } = _ => false;

    public static string StateLine(SpaceDevice d)
    {
        if (!d.Online) return d.LastSeen is { } seen ? "Away " + Since(seen, DateTimeOffset.Now) : "Away";
        if (d.IsPhone) return d.Battery is { } b ? $"{b}%" : "Connected";
        return d.IsPlayingAudio ? "Plays the phone's sound" : d.InUse ? "In use" : "Connected";
    }

    public static string Since(DateTimeOffset then, DateTimeOffset now)
    {
        var t = now - then;
        if (t < TimeSpan.FromMinutes(2)) return "since just now";
        if (t < TimeSpan.FromHours(1)) return $"for {(int)t.TotalMinutes} minutes";
        if (then.ToLocalTime().Date == now.ToLocalTime().Date) return $"since {then.ToLocalTime():t}";
        var days = (now.ToLocalTime().Date - then.ToLocalTime().Date).Days;
        return days == 1 ? "since yesterday" : days < 7 ? $"since {then.ToLocalTime():dddd}" : $"for {days} days";
    }
}
