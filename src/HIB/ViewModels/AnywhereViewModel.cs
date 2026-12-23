// H.I.B: "Reach your devices from anywhere": every device in one honest list, each with a tick or the button that sets it up.
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HIB.Services;

namespace HIB.ViewModels;

public sealed partial class AnywhereItem(string id, MainViewModel main) : ObservableObject
{
    public string Id => id;
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial bool IsReady { get; set; }
    /// <summary>"Off there", "It's away".</summary>
    [ObservableProperty] public partial string State { get; set; } = "";
    [ObservableProperty] public partial string? Button { get; set; }
    public bool HasButton => Button is not null;
    public bool HasState => State.Length > 0;
    public string Spoken => $"{Button}: {Name}";
    partial void OnButtonChanged(string? value) { OnPropertyChanged(nameof(HasButton)); OnPropertyChanged(nameof(Spoken)); }
    partial void OnStateChanged(string value) => OnPropertyChanged(nameof(HasState));
    partial void OnNameChanged(string value) => OnPropertyChanged(nameof(Spoken));
    [RelayCommand] System.Threading.Tasks.Task SetUp() => main.SetUpAnywhere(id);
}

public sealed partial class AnywhereViewModel(AppController app, MainViewModel main) : ViewModelBase
{
    public ObservableCollection<AnywhereItem> Items { get; } = new();
    /// <summary>The desk asks about it: something is missing and the user didn't say "Not now".</summary>
    [ObservableProperty] public partial bool Asks { get; set; }
    [ObservableProperty] public partial bool IsKnown { get; set; }
    public bool IsUnknown => !IsKnown;
    partial void OnIsKnownChanged(bool value) => OnPropertyChanged(nameof(IsUnknown));

    [RelayCommand] void NotNow() { app.Anywhere.Enough(); main.Say("It's in Settings, Phone connection, whenever you want it"); }

    public void Refresh()
    {
        var all = app.Anywhere.All.Select(d => (d.Id, d.Name, Reach: app.Anywhere.Of(d.Id))).Where(d => d.Reach is not null).ToList();
        for (var i = Items.Count - 1; i >= 0; i--) if (all.All(d => d.Id != Items[i].Id)) Items.RemoveAt(i);
        foreach (var d in all)
        {
            var item = Items.FirstOrDefault(x => x.Id == d.Id);
            if (item is null) Items.Add(item = new AnywhereItem(d.Id, main));
            var online = d.Id == DeskViewModel.Self || app.Core.Space.Find(d.Id) is { CanReceive: true };
            item.Name = d.Name;
            item.IsReady = d.Reach == Reach.Yes;
            item.State = d.Reach == Reach.Off ? "Switched off there" : d.Reach == Reach.No && !online ? "Away now" : "";
            item.Button = d.Reach == Reach.No && online ? app.Anywhere.Waiting == d.Id ? "Open again" : "Set up" : null;
        }
        IsKnown = Items.Count > 0;
        Asks = app.Anywhere.Asks;
    }
}
