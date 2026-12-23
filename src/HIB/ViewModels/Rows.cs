// H.I.B: one line of a settings page or of a device's page. All pages are made of these, so they look and work the same,
// and Settings' search can find every one of them.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace HIB.ViewModels;

public abstract class Row : ObservableObject
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    /// <summary>A plain sentence under the title; may change.</summary>
    public Func<string?>? Says { get; init; }
    /// <summary>What people might call it, for the search.</summary>
    public string Words { get; init; } = "";
    public string? Icon { get; init; }
    public Func<bool>? Shown { get; init; }
    /// <summary>Why it can't be used now ("When your phone is connected"), or null when it can.</summary>
    public Func<string?>? Waits { get; init; }

    public string? Why => Waits?.Invoke();
    public bool IsReady => Why is null;
    public string Hint => Why ?? Says?.Invoke() ?? "";
    public bool HasHint => Hint.Length > 0;
    public bool HasIcon => Icon is not null;
    public bool IsShown => Shown?.Invoke() ?? true;
    /// <summary>False for the first line of a group: lines are only drawn between two.</summary>
    public bool HasLine { get; internal set; }

    /// <summary>The line the search led to.</summary>
    public bool IsMarked { get => _marked; set => SetProperty(ref _marked, value); }
    bool _marked;

    /// <summary>Reads everything again.</summary>
    public virtual void Refresh() => OnPropertyChanged(string.Empty);

    public bool Matches(string[] words)
    {
        var all = $"{Title} {Says?.Invoke()} {Words}".ToLowerInvariant();
        return words.All(all.Contains);
    }
}

public sealed class SwitchRow : Row
{
    public required Func<bool> Get { get; init; }
    public required Action<bool> Set { get; init; }
    public bool IsOn
    {
        get => Get();
        set { if (Get() != value) Set(value); Refresh(); }
    }
}

/// <summary>A button at the end of the line.</summary>
public sealed class PressRow : Row
{
    public PressRow() => Press = new RelayCommand(() => { Run!(); Refresh(); });
    public required Func<string> Button { get; init; }
    public required Action Run { get; init; }
    public bool Danger { get; init; }
    public string Label => Button();
    public bool HasButton => Label.Length > 0;
    /// <summary>What a screen reader says for the button: it can't see the line it stands on.</summary>
    public string Spoken => $"{Label}: {Title}";
    public ICommand Press { get; }
}

/// <summary>The whole line opens a page.</summary>
public sealed class PageRow : Row
{
    public PageRow() => Open = new RelayCommand(() => Go!(Page!));
    public required string Page { get; init; }
    public required Action<string> Go { get; init; }
    public ICommand Open { get; }
}

public sealed class ChoiceRow : Row
{
    public required IReadOnlyList<string> Options { get; init; }
    public required Func<int> Get { get; init; }
    public required Action<int> Set { get; init; }
    public int Index
    {
        get => Get();
        set { if (value < 0 || value >= Options.Count || Get() == value) return; Set(value); Refresh(); }
    }
}

public sealed class SliderRow : Row
{
    public double Low { get; init; }
    public double High { get; init; } = 100;
    public double Step { get; init; } = 1;
    public required Func<double> Get { get; init; }
    public required Action<double> Set { get; init; }
    public Func<double, string> Text { get; init; } = v => $"{Math.Round(v)}%";
    public double Value
    {
        get => Get();
        set { if (Math.Abs(Get() - value) > Step / 100) Set(value); OnPropertyChanged(); OnPropertyChanged(nameof(ValueText)); }
    }
    public string ValueText => Text(Get());
}

/// <summary>Something to type and a button that takes it.</summary>
public sealed partial class TextRow : Row
{
    public required Func<string> Get { get; init; }
    public required Action<string> Set { get; init; }
    public string Label { get; init; } = "Save";
    public string Example { get; init; } = "";
    [ObservableProperty] public partial string Text { get; set; } = "";
    /// <summary>There is something new to take.</summary>
    public bool CanSave => Text.Trim() is { Length: > 0 } t && t != Get();
    partial void OnTextChanged(string value) => OnPropertyChanged(nameof(CanSave));
    public TextRow Filled() { Text = Get(); return this; }
    [RelayCommand] void Save() { if (CanSave) Set(Text.Trim()); Refresh(); }
}

/// <summary>Round dots of colour, for a phone's back.</summary>
public sealed class PaintRow : Row
{
    public sealed class Dot(string name, Avalonia.Media.IBrush brush, Func<bool> chosen, Action pick) : ObservableObject
    {
        public string Name => name;
        public Avalonia.Media.IBrush Brush => brush;
        public bool IsChosen => chosen();
        public ICommand Pick { get; } = new RelayCommand(pick);
        internal void Refresh() => OnPropertyChanged(string.Empty);
    }
    public required IReadOnlyList<Dot> Dots { get; init; }
    public override void Refresh() { base.Refresh(); foreach (var d in Dots) d.Refresh(); }
}

/// <summary>A line that opens to show more lines under it: things almost nobody needs.</summary>
public sealed partial class FoldRow : Row
{
    public required IReadOnlyList<Row> Inside { get; init; }
    [ObservableProperty] public partial bool IsOpen { get; set; }
    public string Turn => IsOpen ? Icons.ChevronUp : Icons.ChevronDown;
    partial void OnIsOpenChanged(bool value) => OnPropertyChanged(nameof(Turn));
    [RelayCommand] void Fold() => IsOpen = !IsOpen;
    public override void Refresh() { base.Refresh(); foreach (var r in Inside) { r.HasLine = true; r.Refresh(); } }
}

public sealed class RowGroup : ObservableObject
{
    public string? Title { get; init; }
    /// <summary>Goes to the page these lines are on (the search's results).</summary>
    public ICommand? Open { get; init; }
    public bool HasTitle => Title is not null && Open is null;
    public bool Leads => Open is not null;
    public required IReadOnlyList<Row> Rows { get; init; }
    public bool IsShown => Rows.Any(r => r.IsShown);
    /// <summary>Every line, also those inside a line that opens.</summary>
    public IEnumerable<Row> All => Rows.SelectMany(r => r is FoldRow f ? f.Inside.Prepend(r) : [r]);

    public void Refresh()
    {
        var first = true;
        foreach (var r in Rows)
        {
            if (r.IsShown) { r.HasLine = !first; first = false; }
            r.Refresh();
        }
        OnPropertyChanged(nameof(IsShown));
    }
}
