// H.I.B (docs/SPACE.md §34.6): what the bubble on the desk shows: what plays on every device, one at a time, and what can be done with it.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HIB.Core.Music;
using HIB.Services;

namespace HIB.ViewModels;

/// <summary>A device in "Play on…": what would happen there, or why it can't.</summary>
public sealed class MusicTarget(string id, string name, string icon, MusicDrop drop, bool here, Action go)
{
    public string Id => id;
    public string Name => name;
    public string Icon => icon;
    public string Words => here ? "" : drop.Words;
    public bool IsHere => here;
    public bool Takes => drop.Takes;
    public double Shine => drop.Takes || here ? 1 : 0.5;
    public string Spoken => here ? $"{name}, it plays here" : $"{name}, {drop.Words}";
    public IRelayCommand Go { get; } = new RelayCommand(go, () => drop.Takes);
}

public sealed partial class MusicViewModel : ObservableObject
{
    readonly AppController _app;
    readonly MusicHost _music;
    readonly DispatcherTimer _leaves;
    readonly Dictionary<string, Bitmap> _covers = new();
    string? _chosen;
    double? _last;
    bool _asked, _quiet;
    MusicMoving? _said;

    public MusicViewModel(AppController app)
    {
        (_app, _music) = (app, app.Core.Music);
        _leaves = new DispatcherTimer();
        _leaves.Tick += (_, _) => { _leaves.Stop(); Refresh(); };
        _music.Changed += Later;
        _music.Pictured += _ => Later();
        app.Core.Space.Changed += Later;
        app.Core.Style.Changed += (_, _) => Later();
        Refresh();
    }

    void Later()
    {
        if (_asked) return;
        _asked = true;
        Dispatcher.UIThread.Post(() => { _asked = false; Refresh(); }, DispatcherPriority.Background);
    }

    // ---------------- what plays ----------------

    public IReadOnlyList<MusicSeat> Seats { get; private set; } = [];
    public MusicSeat? Seat { get; private set; }
    /// <summary>Another one looks out behind it.</summary>
    public Bitmap? NextCover { get; private set; }
    public bool HasNext => Seats.Count > 1;
    /// <summary>It is on the desk at all.</summary>
    [ObservableProperty] public partial bool Shows { get; set; }
    [ObservableProperty] public partial bool IsOpen { get; set; }
    /// <summary>The list of devices is out.</summary>
    [ObservableProperty] public partial bool IsWhere { get; set; }
    [ObservableProperty] public partial string Title { get; set; } = "";
    [ObservableProperty] public partial string Artist { get; set; } = "";
    [ObservableProperty] public partial Bitmap? Cover { get; set; }
    [ObservableProperty] public partial bool IsPlaying { get; set; }
    [ObservableProperty] public partial string Where { get; set; } = "";
    [ObservableProperty] public partial string WhereIcon { get; set; } = Icons.Monitor;
    [ObservableProperty] public partial bool CanPlay { get; set; }
    [ObservableProperty] public partial bool CanNext { get; set; }
    [ObservableProperty] public partial bool CanPrevious { get; set; }
    [ObservableProperty] public partial bool CanSeek { get; set; }
    [ObservableProperty] public partial bool HasVolume { get; set; }
    [ObservableProperty] public partial double Volume { get; set; }
    [ObservableProperty] public partial string Note { get; set; } = "";
    [ObservableProperty] public partial string? NoteButton { get; set; }
    public bool HasArtist => Artist.Length > 0;
    public bool HasNote => Note.Length > 0;
    public bool HasNoteButton => NoteButton is not null;
    public bool HasLength => Seat?.Player.Long > 0;
    public string PlayIcon => IsPlaying ? Icons.Pause : Icons.Play;
    public string PlayWord => IsPlaying ? "Pause" : "Play";
    public string Spoken => $"{Title}{(HasArtist ? ", " + Artist : "")}, on {Where}. {(IsPlaying ? "Plays" : "Paused")}. Open";
    public ObservableCollection<MusicTarget> Targets { get; } = [];
    public ObservableCollection<bool> Dots { get; } = [];
    /// <summary>Something of it is another now: the bubble looks again.</summary>
    public event Action? Changed;
    /// <summary>It goes from here to there right now, or just did.</summary>
    public MusicMoving? Moving { get; private set; }

    partial void OnIsPlayingChanged(bool value) { OnPropertyChanged(nameof(PlayIcon)); OnPropertyChanged(nameof(PlayWord)); }
    partial void OnArtistChanged(string value) => OnPropertyChanged(nameof(HasArtist));
    partial void OnNoteChanged(string value) => OnPropertyChanged(nameof(HasNote));
    partial void OnNoteButtonChanged(string? value) => OnPropertyChanged(nameof(HasNoteButton));
    partial void OnIsOpenChanged(bool value)
    {
        // Open it stays with the one that is looked at, also when that is paused; closed it shows what plays.
        _chosen = value ? Seat?.Id : null;
        if (!value) { IsWhere = false; Later(); }
        Changed?.Invoke();
    }
    partial void OnIsWhereChanged(bool value) => Changed?.Invoke();

    public string Name(string device) => device == MusicHost.Self ? _app.Core.Space.ThisDeviceName : _app.Core.Space.Find(device)?.Name ?? device;
    string Icon(string device) => _app.Core.Space.Find(device) is not { } d ? Icons.Monitor : d.IsPhone ? Icons.Smartphone : d.Look?.Kind == "laptop" ? Icons.Laptop : Icons.Monitor;
    public string Corner => _app.Core.Style.BubbleCorner;
    public void Put(string corner) => _app.Core.Style.Set("bubble.corner", corner);

    Bitmap? Picture(MusicSeat? s)
    {
        if (s is null || s.Player.Art.Length == 0) return null;
        if (_covers.TryGetValue(s.Player.Art, out var had)) return had;
        if (_music.Picture(s.Device, s.Player.Art) is not { } bytes) return null;
        if (_covers.Count > 12) _covers.Clear();
        try { return _covers[s.Player.Art] = new Bitmap(new System.IO.MemoryStream(bytes)); } catch { return null; }
    }

    public void Refresh()
    {
        var first = new[] { MusicHost.Self }.Concat(_app.Core.Space.Devices.Select(d => d.Id)).ToList();
        Seats = _music.Row(first);
        var now = _music.Time;
        var plays = Seats.Any(s => s.Player.Playing);
        if (plays) _last = now;
        var shows = _app.Core.Style.Bubble && Seats.Count > 0 && (MusicRules.Shows(plays, _last, now) || _music.Moving is { State: "going" });
        _leaves.Stop();
        if (shows && !plays) { _leaves.Interval = TimeSpan.FromSeconds(Math.Max(1, 121 - (now - (_last ?? now)))); _leaves.Start(); }
        // The one that was chosen, for as long as it's there; else the one that's looked at, while it plays; else the first.
        var seat = Seats.FirstOrDefault(s => s.Id == _chosen) ?? Seats.FirstOrDefault(s => s.Id == Seat?.Id && s.Player.Playing) ?? Seats.FirstOrDefault();
        Seat = seat;
        if (seat is not null)
        {
            var p = seat.Player;
            var heard = p.On ?? seat.Device;
            var there = _music.All.GetValueOrDefault(heard);
            _quiet = true;
            (Title, Artist, IsPlaying, Where, WhereIcon, Cover) = (p.Title, p.Artist, p.Playing, Name(heard), Icon(heard), Picture(seat));
            (CanPlay, CanNext, CanPrevious, CanSeek) = (p.Can.Contains("play"), p.Can.Contains("next"), p.Can.Contains("previous"), p.Can.Contains("seek") && p.Long > 0);
            HasVolume = there?.Volume >= 0;
            if (HasVolume && _setting is null) Volume = there!.Muted ? 0 : there.Volume;
            _quiet = false;
            NextCover = Seats.Count > 1 ? Picture(Seats[(IndexOf(seat) + 1) % Seats.Count]) : null;
            var targets = first.Select(id =>
            {
                var here = heard == id;
                return new MusicTarget(id, Name(id), Icon(id), DropOn(id), here, () => Move(id));
            }).ToList();
            if (!targets.Select(t => (t.Id, t.Name, t.Words, t.IsHere)).SequenceEqual(Targets.Select(t => (t.Id, t.Name, t.Words, t.IsHere)))) { Targets.Clear(); foreach (var t in targets) Targets.Add(t); }
            var dots = Seats.Select(s => s.Id == seat.Id).ToList();
            if (!dots.SequenceEqual(Dots)) { Dots.Clear(); foreach (var d in dots) Dots.Add(d); }
        }
        Said();
        if (!shows) IsOpen = false;
        Shows = shows;
        foreach (var n in new[] { nameof(HasNext), nameof(HasLength), nameof(Spoken), nameof(NextCover) }) OnPropertyChanged(n);
        Changed?.Invoke();
    }
    int IndexOf(MusicSeat s) { for (var i = 0; i < Seats.Count; i++) if (Seats[i].Id == s.Id) return i; return 0; }

    /// <summary>How far the song is, 0 to 1, and in words.</summary>
    public (double Part, string At, string Long) Place()
    {
        if (Seat is not { Player: var p }) return (0, "", "");
        var at = p.Place(_music.Time);
        return (p.Long > 0 ? Math.Clamp(at / (double)p.Long, 0, 1) : 0, MusicRules.Clock(at), p.Long > 0 ? MusicRules.Clock(p.Long) : "");
    }

    // ---------------- pressing ----------------

    [RelayCommand] void Open() { IsOpen = true; }
    [RelayCommand] void Close() { IsOpen = false; }
    [RelayCommand] void ToggleWhere() => IsWhere = !IsWhere;
    [RelayCommand] void PlayPause() => Press(IsPlaying ? "pause" : "play");
    [RelayCommand] void Next() => Press("next");
    [RelayCommand] void Previous() => Press("previous");
    public void Seek(double part) { if (Seat is { } s) Press("seek", (long)(s.Player.Long * Math.Clamp(part, 0, 1))); }

    async void Press(string act, long at = 0)
    {
        if (Seat is not { } s) return;
        if (await _music.DoAsync(s.Device, s.Player.Id, act, at) is { } why) Tell(MusicRules.Words(why, Name(s.Device)));
    }

    /// <summary>To the next or the one before, round and round.</summary>
    public void Step(int by)
    {
        if (Seats.Count < 2 || Seat is null) return;
        _chosen = Seats[(IndexOf(Seat) + by % Seats.Count + Seats.Count) % Seats.Count].Id;
        Refresh();
    }

    Task? _setting;
    partial void OnVolumeChanged(double value)
    {
        if (_quiet || _setting is not null) return;
        // The newest place of the slider, a few times a second.
        _setting = Set();
        async Task Set()
        {
            for (var sent = -1.0; Math.Abs(sent - Volume) >= 0.5;)
            {
                sent = Volume;
                if (Seat is { } s) _ = _music.DoAsync(s.Player.On ?? s.Device, "", "volume", (long)Math.Round(sent));
                await Task.Delay(140);
            }
            _setting = null;
        }
    }

    // ---------------- somewhere else ----------------

    public MusicDrop DropOn(string device) => Seat is { } s ? MusicRules.Drop(s.Player, _music.About(s.Device), _music.About(device)) : MusicDrop.No("");

    public async void Move(string to, string? how = null)
    {
        if (Seat is not { } s) return;
        var drop = DropOn(to);
        if (!drop.Takes) return;
        IsOpen = false;
        _chosen = null;
        await _music.MoveAsync(s.Device, s.Player, to, how ?? drop.Kind);
    }

    Action? _noteRun;
    DispatcherTimer? _noteEnds;
    public void Tell(string what, string? button = null, Action? run = null)
    {
        (Note, NoteButton, _noteRun) = (what, button, run);
        _noteEnds?.Stop();
        _noteEnds = new DispatcherTimer { Interval = TimeSpan.FromSeconds(button is null ? 5 : 9) };
        _noteEnds.Tick += (s, _) => { ((DispatcherTimer)s!).Stop(); (Note, NoteButton) = ("", null); Changed?.Invoke(); };
        _noteEnds.Start();
        Changed?.Invoke();
    }
    [RelayCommand] void RunNote() { var run = _noteRun; (Note, NoteButton, _noteRun) = ("", null, null); run?.Invoke(); }

    /// <summary>How the last move ended, once, in one line.</summary>
    void Said()
    {
        Moving = _music.Moving;
        if (Moving is not { State: not "going" } m || m == _said) return;
        _said = m;
        var to = Name(m.To);
        if (m.State == "failed")
        {
            // The song couldn't be opened there, but its sound can still go.
            var again = m.How == "open" && m.Why is "notFound" or "noApp" or "cant" && Seats.FirstOrDefault(s => s.Device == m.From && s.Player.Id == m.Player) is { } s
                && MusicRules.Drop(s.Player, _music.About(m.From), _music.About(m.To), mayOpen: false) is { Kind: "sound" };
            Tell(MusicRules.Words(m.Why, to), again ? "Send the sound instead" : null, () => Move(m.To, "sound"));
        }
        else if (m.How == "sound") DispatcherTimer.RunOnce(() => { if (_music.PlaysOnBoth) Tell("It plays on both"); }, TimeSpan.FromSeconds(1.2));
        else _chosen = Seats.FirstOrDefault(s => s.Device == m.To && s.Player.Playing)?.Id;
        // Its picture may come out again.
        DispatcherTimer.RunOnce(() => _music.Forget(m), TimeSpan.FromSeconds(0.7));
    }
}
