// H.I.B Guard's elevated window (SPACE.md §23.3): puts the guard on this PC, allows a device after the person compared six digits, forgets
// one, takes the Windows password for the phone's fingerprint, and takes everything off again. It runs in a process of its own with
// administrator rights. What the normal H.I.B says over its pipe is carried mail: names to show and a device's public key. A wrong key
// shows in the digits.
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HIB.Core.Guard;
using HIB.Services;

namespace HIB.ViewModels;

/// <summary>What the window may do to this PC. Windows/GuardSetupActions; a stand-in in tests.</summary>
public interface IGuardSetupActions
{
    /// <summary>The guard that runs here is this version's.</summary>
    bool IsCurrent { get; }
    void Install(Action<string> step);
    void Remove();
    Stream? CallAdmin();
    /// <summary>Network adapters that can wake this PC but aren't allowed to; empty when there's nothing to switch on.</summary>
    string[] SleepingAdapters();
    void LetAdaptersWake();
}

public enum GuardPhase { Working, List, Compare, Password, Failed, Gone }

public sealed partial class GuardDeviceItem(GuardSetupViewModel owner, string link) : ObservableObject
{
    public string Link => link;
    public string Id { get; set; } = "";
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Line { get; set; } = "";
    [ObservableProperty] public partial bool IsAllowed { get; set; }
    [ObservableProperty] public partial bool IsLinked { get; set; }
    [ObservableProperty] public partial bool Unlocks { get; set; }
    public bool CanAllow => IsLinked && !IsAllowed;
    public bool CanFinger => IsAllowed && !Unlocks && link == HIB.Core.Space.SpaceIds.Phone;
    public bool CanForgetFinger => Unlocks;
    public string Icon => link == HIB.Core.Space.SpaceIds.Phone ? Icons.Smartphone : Icons.Monitor;
    public string SpokenAllow => "Allow " + Name;
    public string SpokenRemove => "Remove " + Name;
    [RelayCommand] Task Allow() => owner.OfferAsync(this);
    [RelayCommand] Task Remove() => owner.RemoveAsync(this);
    [RelayCommand] void Finger() => owner.AskPassword(this);
    [RelayCommand] Task ForgetFinger() => owner.ForgetFingerAsync();
    internal void Refresh()
    {
        Line = Unlocks ? "Allowed. Its fingerprint unlocks this PC" : IsAllowed ? "Allowed" : IsLinked ? "Not allowed yet" : "Not connected now";
        OnPropertyChanged(string.Empty);
    }
}

public sealed partial class GuardSetupViewModel : ViewModelBase, IDisposable
{
    readonly IGuardSetupActions _do;
    readonly Stream _hib;
    readonly SemaphoreSlim _asking = new(1, 1);
    readonly CancellationTokenSource _cts = new();
    Stream? _admin;
    string _computer = Environment.MachineName;
    GuardDeviceItem? _with;
    CancellationTokenSource? _wait;

    public GuardSetupViewModel(IGuardSetupActions actions, Stream hib) => (_do, _hib) = (actions, hib);

    public ObservableCollection<GuardDeviceItem> Devices { get; } = new();
    public Action? Close { get; set; }
    /// <summary>How long a device may take to answer.</summary>
    public TimeSpan Patience { get; set; } = TimeSpan.FromSeconds(20);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWorking), nameof(IsList), nameof(IsCompare), nameof(IsPassword), nameof(IsFailed), nameof(IsGone), nameof(Title), nameof(CanTurnOff))]
    public partial GuardPhase Phase { get; set; } = GuardPhase.Working;
    [ObservableProperty] public partial string Status { get; set; } = "Setting it up…";
    [ObservableProperty] public partial string Error { get; set; } = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasNote))] public partial string Note { get; set; } = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(DigitsSpoken))] public partial string Digits { get; set; } = "";
    [ObservableProperty] public partial string Ask { get; set; } = "";
    [ObservableProperty] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial bool HasNoDevices { get; set; }
    [ObservableProperty] public partial bool OffersWake { get; set; }

    public bool HasNote => Note.Length > 0;
    public string DigitsSpoken => string.Join(" ", Digits.Where(char.IsDigit));
    public bool IsWorking => Phase == GuardPhase.Working;
    public bool IsList => Phase == GuardPhase.List;
    public bool IsCompare => Phase == GuardPhase.Compare;
    public bool IsPassword => Phase == GuardPhase.Password;
    public bool IsFailed => Phase == GuardPhase.Failed;
    public bool IsGone => Phase == GuardPhase.Gone;
    public bool CanTurnOff => Phase is GuardPhase.List or GuardPhase.Failed;
    public string Title => Phase switch
    {
        GuardPhase.Compare => "Do these match?", GuardPhase.Password => "Your Windows password", GuardPhase.Failed => "That didn't work", GuardPhase.Gone => "It's off", _ => "Lock screen and admin windows",
    };

    // ---------------- start ----------------

    public async Task StartAsync()
    {
        _ = HearAsync();
        await SetUpAsync();
    }

    [RelayCommand]
    async Task SetUpAsync()
    {
        (Phase, Status, Note) = (GuardPhase.Working, "Setting it up…", "");
        try
        {
            if (!_do.IsCurrent) await Task.Run(() => _do.Install(s => Ui.Post(() => Status = s + "…")));
            _admin?.Dispose();
            _admin = null;
            for (var i = 0; _admin is null && i < 50; i++) if ((_admin = await Task.Run(_do.CallAdmin)) is null) await Task.Delay(100);
            if (_admin is null) { Fail("It was set up, but it doesn't answer. Restart this PC and open this window again."); return; }
            OffersWake = await Task.Run(() => { try { return _do.SleepingAdapters().Length > 0; } catch { return false; } });
            await TellHib(new() { ["t"] = "changed" });
            await RefreshAsync();
            Phase = GuardPhase.List;
        }
        catch (Exception e) { Fail(Plain(e)); }
    }

    static string Plain(Exception e) => e is HIB.Core.Guard.GuardSetupException ? e.Message : "Windows didn't let H.I.B do this: " + e.Message;
    void Fail(string why) => (Error, Phase) = (why, GuardPhase.Failed);

    // ---------------- the guard ----------------

    async Task<JsonObject?> AskGuard(JsonObject m)
    {
        if (_admin is not { } pipe) return null;
        await _asking.WaitAsync();
        try { return await GuardTalk.AskAsync(pipe, m, _cts.Token); }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { return null; }
        finally { _asking.Release(); }
    }
    static bool Ok(JsonObject? o) => o?["ok"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    async Task<GuardStatus?> RefreshAsync()
    {
        if (await AskGuard(new() { ["t"] = "status" }) is not { } o || GuardStatus.Read(o) is not { } s) return null;
        foreach (var d in Devices) (d.IsAllowed, d.Unlocks) = (false, false);
        foreach (var a in s.Devices)
        {
            if (Devices.FirstOrDefault(d => d.Link == a.Link) is not { } item) Devices.Add(item = new(this, a.Link));
            (item.Id, item.IsAllowed, item.Unlocks) = (a.Id, true, s.Unlock == a.Id);
            if (!item.IsLinked) item.Name = a.Name;
        }
        Tidy();
        return s;
    }

    void Tidy()
    {
        for (var i = Devices.Count - 1; i >= 0; i--) if (!Devices[i].IsLinked && !Devices[i].IsAllowed) Devices.RemoveAt(i); else Devices[i].Refresh();
        HasNoDevices = Devices.Count == 0;
    }

    // ---------------- allowing one ----------------

    internal async Task OfferAsync(GuardDeviceItem item)
    {
        if (IsBusy) return;
        (IsBusy, _with, Note) = (true, item, $"Asking {item.Name}…");
        var commit = await AskGuard(new() { ["t"] = "offer", ["device"] = item.Link });
        if (!Ok(commit)) { Over("The guard didn't answer. Try again."); return; }
        await TellHib(new() { ["t"] = "offer", ["device"] = item.Link, ["commit"] = GuardLocal.Str(commit!, "commit") });
        var wait = _wait = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        try { await Task.Delay(Patience, wait.Token); } catch (OperationCanceledException) { return; }
        await AskGuard(new() { ["t"] = "cancel" });
        Over($"{item.Name} didn't answer. H.I.B has to be open on it, in its newest version.");
    }

    void Over(string note) { _wait?.Cancel(); (IsBusy, _with, Digits, Note, Phase) = (false, null, "", note, GuardPhase.List); }

    async Task OnKeyAsync(JsonObject m)
    {
        if (_with is not { } item || GuardLocal.Str(m, "device") != item.Link || Phase != GuardPhase.List) return;
        _wait?.Cancel();
        var shown = await AskGuard(new() { ["t"] = "key", ["device"] = item.Link, ["id"] = GuardLocal.Str(m, "id"), ["name"] = GuardLocal.Str(m, "name") ?? item.Name, ["key"] = GuardLocal.Str(m, "key") });
        if (!Ok(shown)) { Over($"{item.Name} sent something the guard couldn't take. Try again."); return; }
        await TellHib(new() { ["t"] = "reveal", ["device"] = item.Link, ["key"] = GuardLocal.Str(shown!, "key"), ["r"] = GuardLocal.Str(shown!, "r") });
        var digits = GuardLocal.Str(shown!, "digits") ?? "";
        Digits = digits.Length == 6 ? digits[..3] + " " + digits[3..] : digits;
        Ask = $"{item.Name} shows six digits too. Allow it only if they are the same as these.";
        (Note, Phase) = ("", GuardPhase.Compare);
    }

    [RelayCommand]
    async Task Match()
    {
        if (_with is not { } item || Phase != GuardPhase.Compare) return;
        var ok = Ok(await AskGuard(new() { ["t"] = "allow", ["device"] = item.Link }));
        Over(ok ? $"{item.Name} may use this PC now, also while it's locked. Press “They match” on it too." : "That took too long. Try again.");
        await RefreshAsync();
    }

    [RelayCommand]
    async Task NoMatch()
    {
        await AskGuard(new() { ["t"] = "cancel" });
        Over("Nothing was allowed. Try again; if the digits differ again, someone may be in between.");
    }

    internal async Task RemoveAsync(GuardDeviceItem item)
    {
        await AskGuard(new() { ["t"] = "remove", ["device"] = item.Id });
        Note = $"{item.Name} can't use the lock screen any more.";
        await RefreshAsync();
    }

    // ---------------- the fingerprint (§23.5) ----------------

    internal void AskPassword(GuardDeviceItem item)
    {
        if (IsBusy) return;
        (_with, Password, Note, Phase) = (item, "", "", GuardPhase.Password);
    }

    [RelayCommand]
    async Task SavePassword()
    {
        if (_with is not { } item || Phase != GuardPhase.Password || Password.Length == 0 || IsBusy || _admin is not { } pipe) return;
        IsBusy = true;
        var typed = Password.ToCharArray();
        Password = "";
        JsonObject? answer;
        await _asking.WaitAsync();
        try { answer = await GuardTalk.AskPasswordAsync(pipe, item.Id, _computer, typed, _cts.Token); }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { answer = null; }
        finally { _asking.Release(); GuardUnlock.Wipe(typed); }
        if (!Ok(answer)) { (IsBusy, Note) = (false, "Windows says that isn't your password. A PIN doesn't work here: it has to be the password of your account."); return; }
        (Note, Phase) = ($"Now confirm with your finger on {item.Name}…", GuardPhase.List);
        await TellHib(new() { ["t"] = "enrol", ["device"] = item.Link });
        for (var i = 0; i < 120 && !_cts.IsCancellationRequested; i++)
        {
            await Task.Delay(1000);
            if (await RefreshAsync() is { Unlock: { } id } && id == item.Id) { Over($"Done. {item.Name} unlocks this PC with your finger."); return; }
        }
        Over($"{item.Name} didn't confirm. Open Remote on it and try again.");
    }

    [RelayCommand] void Back() => Over("");

    internal async Task ForgetFingerAsync()
    {
        await AskGuard(new() { ["t"] = "forget" });
        Note = "The password was deleted from this PC's guard.";
        await RefreshAsync();
    }

    // ---------------- waking, turning off ----------------

    [RelayCommand]
    async Task LetWake()
    {
        try { await Task.Run(_do.LetAdaptersWake); (OffersWake, Note) = (false, "Switched on. It counts from the next restart of this PC."); }
        catch (Exception e) { Note = Plain(e); }
    }

    [RelayCommand]
    async Task TurnOff()
    {
        (Phase, Status, Note) = (GuardPhase.Working, "Taking it off…", "");
        _admin?.Dispose();
        _admin = null;
        try { await Task.Run(_do.Remove); Phase = GuardPhase.Gone; }
        catch (Exception e) { Fail(Plain(e)); }
        await TellHib(new() { ["t"] = "changed" });
    }

    [RelayCommand] void Done() => Close?.Invoke();

    // ---------------- the normal H.I.B ----------------

    readonly SemaphoreSlim _writing = new(1, 1);
    /// <summary>In order, but never held up for long by an H.I.B that doesn't listen.</summary>
    Task TellHib(JsonObject m) => Task.WhenAny(SayAsync(m), Task.Delay(2000));

    async Task SayAsync(JsonObject m)
    {
        await _writing.WaitAsync();
        try { await GuardTalk.SayAsync(_hib, m, _cts.Token); }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
        finally { _writing.Release(); }
    }

    async Task HearAsync()
    {
        try
        {
            while (await GuardTalk.HearAsync(_hib, _cts.Token) is { } m)
                switch (GuardLocal.Str(m, "t"))
                {
                    case "hello": _computer = GuardLocal.Str(m, "computer") ?? _computer; break;
                    case "links":
                        var now = (m["links"] as JsonArray ?? []).OfType<JsonObject>().Select(l => (Id: GuardLocal.Str(l, "id") ?? "", Name: GuardPairing.Name(GuardLocal.Str(l, "name") ?? "", "A device"))).Where(l => l.Id.Length > 0).Take(GuardBook.MostDevices).ToList();
                        foreach (var d in Devices) d.IsLinked = false;
                        foreach (var l in now)
                        {
                            if (Devices.FirstOrDefault(d => d.Link == l.Id) is not { } item) Devices.Add(item = new(this, l.Id));
                            (item.IsLinked, item.Name) = (true, l.Name);
                        }
                        Tidy();
                        break;
                    case "key": await OnKeyAsync(m); break;
                    case "gone" when _with is { } w && w.Link == GuardLocal.Str(m, "device"): Over($"{w.Name} isn't connected now."); break;
                }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
        if (_cts.IsCancellationRequested || IsWorking || IsGone) return;
        // H.I.B ended: nothing more can be carried, what's done stays.
        foreach (var d in Devices) d.IsLinked = false;
        Tidy();
        Note = "H.I.B was closed. Open it to allow another device.";
    }

    public void Dispose()
    {
        _cts.Cancel();
        _admin?.Dispose();
        _hib.Dispose();
    }
}
