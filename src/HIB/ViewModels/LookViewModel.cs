// H.I.B: how the desk looks, for all devices at once (docs/SPACE.md §32, §33): the landscape behind it, what stands on it and where, and how
// each device acts. Everything touched here is at once the real thing beside the page.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HIB.Core.Look;
using HIB.Core.Space;
using HIB.Desk;
using HIB.Services;

namespace HIB.ViewModels;

/// <summary>One landscape, shown by a small picture of itself.</summary>
public sealed partial class SceneItem(string id, string name, Action<string> pick) : ObservableObject
{
    public string Id => id;
    public string Name => name;
    [ObservableProperty] public partial Bitmap? Picture { get; set; }
    [ObservableProperty] public partial bool IsSelected { get; set; }
    public bool IsComing => Picture is null;
    partial void OnPictureChanged(Bitmap? value) => OnPropertyChanged(nameof(IsComing));
    [RelayCommand] void Pick() => pick(id);
}

/// <summary>A word to press, one of a few.</summary>
public sealed partial class WordItem(string id, string name, Action<string> pick) : ObservableObject
{
    public string Id => id;
    public string Name => name;
    [ObservableProperty] public partial bool IsSelected { get; set; }
    [RelayCommand] void Pick() => pick(id);
}

/// <summary>A device in the list "On the desk".</summary>
public sealed partial class OnDeskItem(string id, string name, string icon, Action<string, bool> show) : ObservableObject
{
    public string Id => id;
    public string Name => name;
    public string IconPath => icon;
    public bool IsShown { get; set { if (SetProperty(ref field, value) && !Quiet) show(id, value); } }
    internal bool Quiet;
}

/// <summary>Something that can happen at a device, and how it acts then. One at a time shows what there is to choose.</summary>
public sealed partial class ActItem(string what, string title, IReadOnlyList<WordItem> choices, Action<ActItem> open) : ObservableObject
{
    [ObservableProperty] public partial bool IsOpen { get; set; }
    [ObservableProperty] public partial string Now { get; set; } = "";
    public string Spoken => $"{title}: {Now}";
    partial void OnNowChanged(string value) => OnPropertyChanged(nameof(Spoken));
    [RelayCommand] void Open() => open(this);
    public string What => what;
    public string Title => title;
    public IReadOnlyList<WordItem> Choices => choices;
}

public sealed partial class LookViewModel : ViewModelBase
{
    readonly AppController _app;
    readonly MainViewModel _main;
    StyleHost Style => _app.Core.Style;

    public LookViewModel(AppController app, MainViewModel main)
    {
        (_app, _main) = (app, main);
        Panes = [new("land", "Landscape", Turn), new("things", "On the desk", Turn), new("acts", "How they act", Turn)];
        Scenes = Landscapes.Ids.Zip(Landscapes.Names, (id, name) => new SceneItem(id, name, s => { Style.Set("scene", s); Refresh(); })).ToList();
        Times = Landscapes.Times.Zip(Landscapes.TimeNames, (id, name) => new WordItem(id, name, t => { Style.Set("scene.time", t); Refresh(); Paint(); })).ToList();
        Style.Changed += (_, from) => Ui.Post(() => { Refresh(); if (from is not null) Paint(); });
        app.Core.Space.Changed += () => Ui.Post(Refresh);
        app.Desk.Changed += () => Ui.Post(Refresh);
        Refresh();
    }

    public IReadOnlyList<WordItem> Panes { get; }
    public IReadOnlyList<SceneItem> Scenes { get; }
    public IReadOnlyList<WordItem> Times { get; }
    public ObservableCollection<OnDeskItem> OnDesk { get; } = new();
    /// <summary>Whose acting is chosen.</summary>
    public ObservableCollection<WordItem> Who { get; } = new();
    public ObservableCollection<ActItem> Acts { get; } = new();

    [ObservableProperty] public partial string Pane { get; set; } = "land";
    public bool IsLand => Pane == "land";
    public bool IsThings => Pane == "things";
    public bool IsActs => Pane == "acts";
    void Turn(string pane) { Pane = pane; Refresh(); }
    partial void OnPaneChanged(string value) { OnPropertyChanged(nameof(IsLand)); OnPropertyChanged(nameof(IsThings)); OnPropertyChanged(nameof(IsActs)); }

    /// <summary>Blue has no hours and no wind.</summary>
    public bool HasWeather => Style.Scene != Landscapes.Blue && !IsStill;
    /// <summary>Without 3D there are no landscapes: said, with the way to them.</summary>
    public bool IsStill => _app.Desk.Flat || _app.DeskStart.StaysStill || HIB.Views.Desk.DeskSurfaces.Why is not null;
    [RelayCommand] void Move() { _app.DeskStart.TryAgain(); HIB.Views.Desk.DeskSurfaces.TryAgain(); _app.Desk.Flat = false; Refresh(); }

    public double Wind { get => Style.Wind; set { if (Style.Wind != (int)value) { Style.Set("scene.wind", (int)value); OnPropertyChanged(); } } }
    public bool IsShared { get => Style.On; set { Style.On = value; OnPropertyChanged(); } }
    public bool IsPlaced => Style.All.Any(p => p.Key.StartsWith("stand.") && p.Value.V.ValueKind != System.Text.Json.JsonValueKind.Null);

    [RelayCommand] void Arrange() => _main.Navigate("arrange");
    [RelayCommand] void TidyUp() { Style.TidyUp(); Refresh(); }

    /// <summary>The page is there: its pictures, as light as it is now.</summary>
    public void Paint()
    {
        var hour = Landscapes.Hour(Style.Time, DateTime.Now);
        foreach (var s in Scenes) LandPictures.Get(s.Id, hour, p => Ui.Post(() => s.Picture = Bitmap(p)));
    }

    static Bitmap Bitmap(DeskPicture p)
    {
        var b = new WriteableBitmap(new PixelSize(p.W, p.H), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Opaque);
        using (var f = b.Lock()) for (var y = 0; y < p.H; y++) Marshal.Copy(p.Rgba, y * p.W * 4, f.Address + y * f.RowBytes, p.W * 4);
        return b;
    }

    /// <summary>The device as the shared look knows it: this PC has its name there.</summary>
    string Key(string device) => device == DeskViewModel.Self ? _app.Core.Space.ThisDeviceName : device;

    string _who = "";

    public void Refresh()
    {
        foreach (var p in Panes) p.IsSelected = p.Id == Pane;
        foreach (var s in Scenes) s.IsSelected = s.Id == Style.Scene;
        foreach (var t in Times) t.IsSelected = t.Id == Style.Time;

        var all = _app.Core.Space.Devices.Select(d => (d.Id, d.Name, Icon: d.IsPhone ? Icons.Smartphone : d.Look?.Kind == "laptop" ? Icons.Laptop : Icons.Monitor)).ToList();
        all.Insert(0, (DeskViewModel.Self, _app.Core.Space.ThisDeviceName, Icons.Monitor));
        var things = all.Concat(_app.Core.Roam.SharedMonitors.Where(m => m.HasSelf).Select(m => ("monitor:" + m.Key, m.Name, Icons.MonitorDown))).ToList();
        things.Add(("bubble", "What plays", Icons.Music));
        Match(OnDesk, things.Select(t => t.Item1 + t.Item2).ToList(), i => i.Id + i.Name, k => { var t = things.First(x => x.Item1 + x.Item2 == k); return new OnDeskItem(t.Item1, t.Item2, t.Item3, Show); });
        foreach (var i in OnDesk)
        {
            i.Quiet = true;
            i.IsShown = i.Id == "bubble" ? Style.Bubble : !Style.Hidden(Key(i.Id));
            i.Quiet = false;
        }

        if (all.All(a => a.Id != _who)) _who = all.Any(a => a.Id == SpaceIds.Phone) ? SpaceIds.Phone : DeskViewModel.Self;
        Match(Who, all.Select(a => a.Id + "\n" + a.Name).ToList(), i => i.Id + "\n" + i.Name, k => new WordItem(k.Split('\n')[0], k.Split('\n')[1], w => { _who = w; Refresh(); }));
        foreach (var w in Who) w.IsSelected = w.Id == _who;
        var events = Hears(_who).ToList();
        Match(Acts, events.Select(e => _who + e).ToList(), i => i.What, k => { var what = k[_who.Length..]; var who = _who; return new ActItem(k, Title(what), Core.Look.Acts.Choices(what).Select(c => new WordItem(c, Name(c), how => Choose(who, what, how))).ToList(), Open); });
        if (Acts.Count > 0 && Acts.All(a => !a.IsOpen)) Acts[0].IsOpen = true;
        foreach (var a in Acts)
        {
            var now = Style.Act(a.What[_who.Length..], Key(_who));
            foreach (var c in a.Choices) c.IsSelected = c.Id == now;
            a.Now = Name(now);
        }
        foreach (var name in new[] { nameof(HasWeather), nameof(IsStill), nameof(Wind), nameof(IsShared), nameof(IsPlaced) }) OnPropertyChanged(name);
    }

    /// <summary>What this desk hears of a device: anything else would be a choice that never shows.</summary>
    IEnumerable<string> Hears(string device)
    {
        if (device == SpaceIds.Phone) return Core.Look.Acts.Events;
        return device == DeskViewModel.Self ? [Core.Look.Acts.Message, Core.Look.Acts.File, Core.Look.Acts.Music, Core.Look.Acts.Low, Core.Look.Acts.Press] : [Core.Look.Acts.File, Core.Look.Acts.Music, Core.Look.Acts.Press];
    }

    void Choose(string device, string what, string how)
    {
        Style.Set(StyleRules.Act(what, Key(device)), how);
        Refresh();
        // It shows it right away, beside the page.
        _main.Desk.Rehearse(device, how);
    }

    void Open(ActItem item) { foreach (var a in Acts) a.IsOpen = a == item; }

    void Show(string id, bool on)
    {
        if (id == "bubble") Style.Set("bubble", on); else Style.Set(StyleRules.Hide(Key(id)), on ? null : true);
        Refresh();
    }

    static string Title(string what) => what switch
    {
        Core.Look.Acts.Message => "When a message comes", Core.Look.Acts.Call => "When it rings", Core.Look.Acts.File => "When something lands there",
        Core.Look.Acts.Music => "While it plays", Core.Look.Acts.Low => "When its battery is low", _ => "When I press it",
    };

    static string Name(string how) => how switch
    {
        "none" => "Nothing", "glow" => "Glow", "nod" => "Nod", "hop" => "Hop", "shake" => "Shake", "buzz" => "Buzz", "note" => "Show a card", "ring" => "Ring", "catch" => "Catch it",
        "breathe" => "Breathe", "dim" => "Get tired", "forward" => "Come forward", "lift" => "Lift", _ => "Stay",
    };

    /// <summary>Makes the list the same as <paramref name="want"/> without touching what may stay.</summary>
    static void Match<T>(ObservableCollection<T> list, IReadOnlyList<string> want, Func<T, string> key, Func<string, T> make)
    {
        for (var i = list.Count - 1; i >= 0; i--) if (!want.Contains(key(list[i]))) list.RemoveAt(i);
        for (var i = 0; i < want.Count; i++)
        {
            var at = -1;
            for (var j = i; j < list.Count; j++) if (key(list[j]) == want[i]) { at = j; break; }
            if (at < 0) list.Insert(i, make(want[i])); else if (at != i) list.Move(at, i);
        }
    }
}
