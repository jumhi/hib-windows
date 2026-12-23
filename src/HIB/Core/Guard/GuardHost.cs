// H.I.B Guard, the normal app's side (SPACE.md §23.3): it tells the linked devices how the guard stands, opens the elevated window, and
// carries that window's messages to a device and back. It decides nothing: it never sees a private key, a password or a typed letter, and
// what a program could do by pretending to be this part ends at the six digits a person compares.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using HIB.Core.Link;
using HIB.Core.Space;

namespace HIB.Core.Guard;

/// <summary>What the app needs to know and do about the guard on this PC. Windows/WindowsGuardSystem.cs; nothing elsewhere; a stand-in in tests.</summary>
public interface IGuardSystem
{
    /// <summary>Can there be a guard on this system at all?</summary>
    bool IsAvailable { get; }
    bool IsManaged();
    bool IsInstalled();
    /// <summary>The guard's open pipe, or null when it doesn't run.</summary>
    Stream? Call();
    /// <summary>Asks Windows for administrator rights and opens the window with this pipe. False: the person said no.</summary>
    bool OpenSetup(string pipe);
}

public sealed class NoGuardSystem : IGuardSystem
{
    public bool IsAvailable => false;
    public bool IsManaged() => false;
    public bool IsInstalled() => false;
    public Stream? Call() => null;
    public bool OpenSetup(string pipe) => false;
}

public enum GuardStands { NotHere, Managed, Off, Starting, Ready }

public sealed class GuardHost : IDisposable
{
    readonly LinkBus _bus;
    readonly IGuardSystem _system;
    readonly CancellationTokenSource _cts = new();
    readonly SemaphoreSlim _look = new(0);
    readonly SemaphoreSlim _writing = new(1, 1);
    readonly Lazy<bool> _managed;
    Stream? _open, _window;
    volatile bool _installed;

    public GuardHost(LinkBus bus, IGuardSystem system, string computer)
    {
        (_bus, _system, Computer) = (bus, system, computer);
        _managed = new(() => system.IsAvailable && system.IsManaged());
        bus.Heard += OnHeard;
        bus.Linked += OnLinked;
    }

    public string Computer { get; set; }
    public GuardStatus? Status { get; private set; }
    public event Action? Changed;
    public event Action<string>? Log;

    /// <summary>A device drives this PC through the guard now: what moves here isn't a hand at this PC (§23.4).</summary>
    public bool Drives => Status?.Driver is not null;

    public GuardStands Stands => !_system.IsAvailable ? GuardStands.NotHere : _managed.Value ? GuardStands.Managed : Status is not null ? GuardStands.Ready : _installed ? GuardStands.Starting : GuardStands.Off;
    public bool Allows(string link) => Status?.Devices.Any(d => d.Link == link) ?? false;
    /// <summary>The device whose finger opens this PC, as H.I.B's links call it.</summary>
    public string? UnlockLink => Status is { Unlock: { } id } s ? s.Devices.FirstOrDefault(d => d.Id == id)?.Link : null;
    public bool IsWindowOpen => _window is not null;

    public void Start() { if (_system.IsAvailable) _ = WatchAsync(); }

    // ---------------- how it stands ----------------

    async Task WatchAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                _installed = !_managed.Value && _system.IsInstalled();
                using var pipe = _installed ? _system.Call() : null;
                if (pipe is not null)
                {
                    _open = pipe;
                    while (await GuardTalk.HearAsync(pipe, _cts.Token).ConfigureAwait(false) is { } m)
                        if (GuardStatus.Read(m) is { } s) Set(s);
                }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or UnauthorizedAccessException) { }
            catch (Exception e) { Write("[guard] " + e.GetType().Name); }
            _open = null;
            Set(null);
            try { await _look.WaitAsync(TimeSpan.FromSeconds(_installed ? 2 : 30), _cts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>What is in front here: the guard's word, or what H.I.B itself noticed when that is newer or there is no guard.</summary>
    public string Desk => Status is { Desk: not GuardState.AtUser and var front } ? front : _locked ? GuardState.AtLock : GuardState.AtUser;
    volatile bool _locked;

    /// <summary>Windows told H.I.B that this PC was locked or opened.</summary>
    public void ReportLock(bool locked)
    {
        if (_locked == locked) return;
        _locked = locked;
        TellDesk();
    }

    void TellDesk()
    {
        var now = Desk;
        if (Interlocked.Exchange(ref _toldDesk, now) != now) _bus.SendAll("guardState", StateFor);
    }
    string _toldDesk = GuardState.AtUser;

    void Set(GuardStatus? now)
    {
        var (before, was) = (Status, _lastStands);
        Status = now;
        _lastStands = Stands;
        if (before is null && now is null && was == _lastStands) return;
        Changed?.Invoke();
        TellDesk();
        // Devices hear about it when it changes for them, not each time somebody takes the mouse.
        _bus.SendAll("guardState", id => was != _lastStands || before?.Devices.Any(d => d.Link == id) != now?.Devices.Any(d => d.Link == id) ? StateFor(id) : null);
    }
    GuardStands _lastStands = GuardStands.NotHere;

    /// <summary>§23.3 guardState for one device.</summary>
    public object? StateFor(string link) => Stands == GuardStands.NotHere ? null : new Dictionary<string, object?>
    {
        ["state"] = Stands switch { GuardStands.Managed => "managed", GuardStands.Ready => "ready", _ => "off" }, ["device"] = Allows(link), ["desk"] = Desk, ["port"] = GuardServerOptions.DefaultPort,
    };

    void OnLinked(string id, bool on)
    {
        if (on && StateFor(id) is { } state) _ = _bus.SendAsync(id, "guardState", state);
        _ = TellWindowAsync(Links());
    }

    public void Stop()
    {
        if (_open is { } pipe) _ = Task.Run(async () => { try { await GuardTalk.SayAsync(pipe, new() { ["t"] = "stop" }).ConfigureAwait(false); } catch { } });
    }

    // ---------------- the elevated window ----------------

    /// <summary>Opens it, after Windows asked. Returns when it's closed; false when the person said no.</summary>
    public async Task<bool> SetUpAsync()
    {
        if (Stands is GuardStands.NotHere or GuardStands.Managed || _window is not null) return false;
        // A name nobody can guess, one caller. Whoever got in first could send a device a wrong promise, and the digits wouldn't match.
        var name = "HIB-GuardSetup-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
        using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        if (!await Task.Run(() => _system.OpenSetup(name)).ConfigureAwait(false)) return false;
        using var soon = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        soon.CancelAfter(TimeSpan.FromMinutes(1));
        try { await pipe.WaitForConnectionAsync(soon.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return false; }
        await ServeWindowAsync(pipe).ConfigureAwait(false);
        return true;
    }

    /// <summary>Carries until the window closes.</summary>
    public async Task ServeWindowAsync(Stream pipe)
    {
        _window = pipe;
        Changed?.Invoke();
        try
        {
            await TellWindowAsync(new() { ["t"] = "hello", ["computer"] = Computer }).ConfigureAwait(false);
            await TellWindowAsync(Links()).ConfigureAwait(false);
            while (await GuardTalk.HearAsync(pipe, _cts.Token).ConfigureAwait(false) is { } m)
            {
                var to = GuardLocal.Str(m, "device") ?? "";
                switch (GuardLocal.Str(m, "t"))
                {
                    case "offer": await Send(to, "guardOffer", new { id = Computer, commit = GuardLocal.Str(m, "commit"), port = GuardServerOptions.DefaultPort }).ConfigureAwait(false); break;
                    case "reveal": await Send(to, "guardReveal", new { key = GuardLocal.Str(m, "key"), r = GuardLocal.Str(m, "r") }).ConfigureAwait(false); break;
                    // §23.5: the phone sends its key over the sealed line; this only wakes it up.
                    case "enrol": await Send(to, "unlockEnrollRequest", new { name = Computer, via = "guard" }).ConfigureAwait(false); break;
                    case "changed": _look.Release(); break;
                }
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            _window = null;
            _look.Release();
            Changed?.Invoke();
        }
        async Task Send(string to, string type, object data)
        {
            if (!await _bus.SendAsync(to, type, data).ConfigureAwait(false)) await TellWindowAsync(new() { ["t"] = "gone", ["device"] = to }).ConfigureAwait(false);
        }
    }

    JsonObject Links()
    {
        var all = new JsonArray();
        foreach (var (id, name) in _bus.Devices) all.Add(new JsonObject { ["id"] = id, ["name"] = name });
        return new() { ["t"] = "links", ["links"] = all };
    }

    async Task TellWindowAsync(JsonObject m)
    {
        if (_window is not { } pipe) return;
        await _writing.WaitAsync().ConfigureAwait(false);
        try { await GuardTalk.SayAsync(pipe, m, _cts.Token).ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
        finally { _writing.Release(); }
    }

    void OnHeard(string from, string type, JsonElement d)
    {
        if (type != "guardKey" || d.ValueKind != JsonValueKind.Object) return;
        _ = TellWindowAsync(new() { ["t"] = "key", ["device"] = from, ["id"] = d.Str("device"), ["name"] = d.Str("name"), ["key"] = d.Str("key") });
    }

    void Write(string line) { try { Log?.Invoke(line); } catch { } }

    public void Dispose()
    {
        _cts.Cancel();
        _bus.Heard -= OnHeard;
        _bus.Linked -= OnLinked;
    }
}
