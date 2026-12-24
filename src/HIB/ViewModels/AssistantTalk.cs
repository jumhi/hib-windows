// H.I.B: the Assistant page: the conversation that is open, the last ten to go back to, talking, and what it remembers.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HIB.Features.PhoneAgent;
using HIB.Services;

namespace HIB.ViewModels;

/// <summary>Something that was said, as it stands in the conversation.</summary>
public sealed class SaidLine(TalkLine line, bool isNew)
{
    public TalkLine Line => line;
    public string Text => line.Text;
    public bool IsYou => line.Who == TalkWho.You;
    public bool IsProblem => line.Who == TalkWho.Problem;
    /// <summary>It comes in while one looks on.</summary>
    public bool IsNew => isNew;
}

/// <summary>A conversation at the side; or the day the ones below it are from.</summary>
public sealed partial class PastRow(string text, string? id, bool isOn, Action<string>? open, Action<string>? forget)
{
    public string Text => text;
    public string? Id => id;
    public bool IsDay => id is null;
    public bool IsTalk => id is not null;
    public bool IsOn => isOn;
    public string DeleteName => $"Delete “{text}”";
    [RelayCommand] void Open() { if (id is not null) open?.Invoke(id); }
    [RelayCommand] void Delete() { if (id is not null) forget?.Invoke(id); }
}

/// <summary>One thing it remembers: read, put right, or taken away.</summary>
public sealed partial class MemoryRow(string text, AssistantHabits habits, Action<string?> says) : ObservableObject
{
    public string Text => text;
    public string EditName => $"Put right: {text}";
    public string ForgetName => $"Forget: {text}";
    [ObservableProperty] public partial bool IsEditing { get; set; }
    [ObservableProperty] public partial string Words { get; set; } = text;
    [RelayCommand] void Edit() { Words = text; says(null); IsEditing = true; }
    [RelayCommand] void Cancel() { says(null); IsEditing = false; }
    [RelayCommand] void Save() { var no = habits.Correct(text, Words); says(no); if (no is null) IsEditing = false; }
    [RelayCommand] void Forget() { says(null); habits.Remove(text); }
}

/// <summary>Something it does by itself: on, off, or gone.</summary>
public sealed partial class RoutineRow(Routine routine, AssistantHabits habits)
{
    public string Text => routine.Text;
    public string Says { get; } = routine.Says() is { Length: > 0 } s ? char.ToUpperInvariant(s[0]) + s[1..] : "";
    public string RemoveName => $"Remove: {routine.Text}";
    public bool IsOn { get => routine.On; set { if (value != routine.On) habits.Switch(routine.Id, value); } }
    [RelayCommand] void Remove() => habits.RemoveRoutine(routine.Id);
}

public partial class PhoneAgentViewModel
{
    /// <summary>To another place of the app.</summary>
    public Action<string>? Go { get; init; }
    Talks Book => Agent.Talks;
    public TalkSession Talk => _f.Talk;
    static readonly HashSet<string> ForThePage = [nameof(TalkSession.Phase), nameof(TalkSession.LeavesIn), nameof(TalkSession.Problem), nameof(TalkSession.IsMuted)];

    void BeginTalks()
    {
        Book.Changed += () => Ui.Post(ReadBook);
        Talk.PropertyChanged += (_, e) => { if (e.PropertyName is { } n && ForThePage.Contains(n)) Ui.Post(TalkChanged); };
        ReadBook();
    }

    /// <summary>It is opened: what fits now may be something else than the last time.</summary>
    public void Shown() { ReadBook(); OnPropertyChanged(nameof(Examples)); OnPropertyChanged(nameof(NeedsPhone)); }

    // ---------------- which part ----------------

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowTalk))] public partial bool ShowSettings { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowTalk))] public partial bool ShowMemory { get; set; }
    public bool ShowTalk => !ShowSettings && !ShowMemory;
    public bool NewIsOn => IsNew && ShowTalk;
    partial void OnShowSettingsChanged(bool value) { if (value) ShowMemory = false; ReadBook(); }
    partial void OnShowMemoryChanged(bool value) { if (value) ShowSettings = false; IsClearing = false; MemoryNo = null; ReadBook(); }

    // ---------------- the conversation ----------------

    public ObservableCollection<SaidLine> Lines { get; } = [];
    public ObservableCollection<PastRow> Past { get; } = [];
    string? _shown;
    public bool IsNew => _shown is null;
    public bool IsEmpty => Lines.Count == 0 && !Agent.IsRunning;
    public bool HasPast => Past.Count > 0;
    /// <summary>The last conversation, as long as somebody may still have it in mind.</summary>
    public PastRow? Last => Book.Past.FirstOrDefault(t => DateTime.Now - t.Last() < TalkRules.Fresh) is { } t ? new($"Go on with “{TalkRules.Title(t)}”", t.Id, false, OpenTalk, null) : null;

    void ReadBook()
    {
        var (all, now) = (Book.Past, DateTime.Now);
        var here = Book.Current;
        var (lines, same) = (here?.Lines ?? [], here?.Id == _shown);
        _shown = here?.Id;
        // Only what is new comes in; what stands there already stays where it is.
        var keep = 0;
        while (same && keep < Lines.Count && keep < lines.Count && Lines[keep].Line == lines[keep]) keep++;
        while (Lines.Count > keep) Lines.RemoveAt(Lines.Count - 1);
        for (var i = keep; i < lines.Count; i++) Lines.Add(new(lines[i], i == lines.Count - 1 && now - lines[i].At < TimeSpan.FromSeconds(3)));

        var rows = new List<PastRow>();
        string? day = null;
        foreach (var t in all)
        {
            if (TalkRules.Day(t.Last(), now) is var d && d != day) rows.Add(new(day = d, null, false, null, null));
            rows.Add(new(TalkRules.Title(t), t.Id, t.Id == _shown && ShowTalk, OpenTalk, Book.Forget));
        }
        if (!rows.Select(r => (r.Text, r.Id, r.IsOn)).SequenceEqual(Past.Select(r => (r.Text, r.Id, r.IsOn)))) { Past.Clear(); foreach (var r in rows) Past.Add(r); }
        foreach (var n in new[] { nameof(IsNew), nameof(NewIsOn), nameof(IsEmpty), nameof(HasPast), nameof(Last), nameof(DidShown), nameof(Doing) }) OnPropertyChanged(n);
    }

    void OpenTalk(string id) { ShowSettings = ShowMemory = false; Book.GoOn(id); }
    [RelayCommand] void NewTalk() { ShowSettings = ShowMemory = false; Book.Begin(); Writes?.Invoke(); }
    /// <summary>Now one writes: the line at the bottom takes the keys.</summary>
    public event Action? Writes;

    /// <summary>Three things it can really do here and now.</summary>
    public IReadOnlyList<string> Examples
    {
        get
        {
            var other = _app.Core.SpaceEngine.Devices.FirstOrDefault(d => d.Online && d.Id != HIB.Core.Space.SpaceIds.Phone && d.Id != _app.Core.SpaceEngine.ThisDeviceName)?.Name;
            string?[] all = [other is null ? null : $"What is open on {other}?", AdbReady ? "What did I miss on my phone?" : null, "Find my newest document", "Every weekday at 8, tell me what is in my calendar", "Write a polite email that I'll be late"];
            return all.OfType<string>().Take(3).ToList();
        }
    }
    [RelayCommand] void TryExample(string text) { Agent.Prompt = text; Run(); }
    public bool NeedsKey => !Agent.HasApiKey;
    public bool NeedsPhone => Agent.HasApiKey && !AdbReady && _app.Core.Link.IsConnected;
    [RelayCommand] void AddKey() => ShowSettings = true;
    [RelayCommand] void ConnectPhone() => Go?.Invoke("phone");

    // ---------------- what it does now ----------------

    /// <summary>The step it is at, in its own words; before the first one what it waits for.</summary>
    public string Doing => Agent.Steps.LastOrDefault(s => s.Kind is PhoneAgentStepKind.Action or PhoneAgentStepKind.Thought)?.Title is { Length: > 0 } step ? step : Agent.Status.Length == 0 ? "One moment" : Agent.Status;
    /// <summary>A conversation other than the open one is being worked on.</summary>
    public string? DoingElsewhere => Agent.IsRunning && Agent.RunningTalk != _shown && Book.Past.FirstOrDefault(t => t.Id == Agent.RunningTalk) is { } t ? TalkRules.Title(t) : null;
    public byte[]? Picture => Agent.Steps.LastOrDefault(s => s.Thumbnail is not null)?.Thumbnail;
    public bool HasPicture => Picture is not null;
    public bool Works => !HasQuestion && !HasConfirmation;

    int Did => Agent.Steps.Count(s => s.Kind is PhoneAgentStepKind.Action);
    /// <summary>Under the last answer: every step, with a picture of each.</summary>
    public bool DidShown => !Agent.IsRunning && Did > 0 && Agent.RunningTalk == _shown;
    public string DidWords => Did == 1 ? "What it did, in one step" : $"What it did, in {Did} steps";
    [ObservableProperty] public partial bool ShowSteps { get; set; }
    [RelayCommand] void ToggleSteps() => ShowSteps = !ShowSteps;

    void StepsChanged()
    {
        // A picture comes a moment after its step.
        foreach (var s in Agent.Steps) { s.PropertyChanged -= StepChanged; s.PropertyChanged += StepChanged; }
        foreach (var n in new[] { nameof(HasSteps), nameof(Doing), nameof(Picture), nameof(HasPicture), nameof(DidShown), nameof(DidWords) }) OnPropertyChanged(n);
    }
    void StepChanged(object? sender, PropertyChangedEventArgs e) => Ui.Post(() => { OnPropertyChanged(nameof(Picture)); OnPropertyChanged(nameof(HasPicture)); });

    void RunChanged()
    {
        if (Agent.IsRunning) ShowSteps = false;
        foreach (var n in new[] { nameof(IsEmpty), nameof(Doing), nameof(DoingElsewhere), nameof(DidShown), nameof(DidWords), nameof(Picture), nameof(HasPicture) }) OnPropertyChanged(n);
    }

    // ---------------- talking ----------------

    public string TalkWords => Talk.LeavesIn is { } s and > 0 ? $"Leaving in {s}" : Talk.IsMuted && Talk.Phase == TalkPhase.Listening ? "Muted. I can't hear you" : Talk.Phase switch
    {
        TalkPhase.Listening => "I'm listening",
        TalkPhase.Hearing => "Go on",
        TalkPhase.Understanding => "One moment",
        TalkPhase.Working => HasConfirmation ? "It needs your yes" : "Working on it",
        TalkPhase.Speaking => "Speaking",
        _ => "",
    };
    public bool IsLeaving => Talk.LeavesIn is > 0;
    public string? TalkNo => Talk.Problem;
    public string MuteName => Talk.IsMuted ? "Listen again" : "Mute";
    void TalkChanged() { foreach (var n in new[] { nameof(TalkWords), nameof(IsLeaving), nameof(TalkNo), nameof(MuteName) }) OnPropertyChanged(n); }

    [RelayCommand] void ToggleTalk() { if (Talk.IsOn) Talk.Stop(); else { ShowSettings = ShowMemory = false; Talk.Start(); } }
    [RelayCommand] void EndTalk() => Talk.Stop();
    [RelayCommand] void Mute() => Talk.IsMuted = !Talk.IsMuted;
    [RelayCommand] void Stay() => Talk.Stay();
    public string[] LeaveOptions { get; } = Leaving.Choices.Select(Leaving.Words).ToArray();
    public int LeaveIndex { get => Math.Max(0, Array.IndexOf(Leaving.Choices, Talk.LeavesAfter)); set { if (value >= 0 && value < Leaving.Choices.Length) Talk.LeavesAfter = Leaving.Choices[value]; } }

    // ---------------- memory ----------------

    public ObservableCollection<MemoryRow> Notes { get; } = [];
    public ObservableCollection<RoutineRow> Routines { get; } = [];
    public bool NoNotes => Notes.Count == 0;
    public bool NoRoutines => Routines.Count == 0;
    [ObservableProperty] public partial string Adding { get; set; } = "";
    public bool CanAdd => Adding.Trim().Length > 0;
    partial void OnAddingChanged(string value) => OnPropertyChanged(nameof(CanAdd));
    /// <summary>Why something wasn't kept.</summary>
    [ObservableProperty] public partial string? MemoryNo { get; set; }
    [ObservableProperty] public partial bool IsClearing { get; set; }
    public string ClearWords => Notes.Count == 1 ? "Forget the one thing it remembers?" : $"Forget all {Notes.Count} things it remembers?";
    [RelayCommand] void AddNote() { if (!CanAdd) return; MemoryNo = Agent.Habits.Remember(Adding); if (MemoryNo is null) Adding = ""; }
    [RelayCommand] void AskClear() => IsClearing = true;
    [RelayCommand] void KeepNotes() => IsClearing = false;
    [RelayCommand] void ClearNotes() { IsClearing = false; Agent.Habits.ForgetAll(); }

    void HabitRows()
    {
        var h = Agent.Habits;
        // The newest first: it's the one that was just said.
        var notes = h.Notes.Reverse().ToList();
        if (!notes.SequenceEqual(Notes.Select(n => n.Text))) { Notes.Clear(); foreach (var n in notes) Notes.Add(new(n, h, no => MemoryNo = no)); }
        Routines.Clear();
        foreach (var r in h.Routines) Routines.Add(new(r, h));
        foreach (var n in new[] { nameof(NoNotes), nameof(NoRoutines), nameof(ClearWords) }) OnPropertyChanged(n);
        if (Notes.Count == 0) IsClearing = false;
    }
}
