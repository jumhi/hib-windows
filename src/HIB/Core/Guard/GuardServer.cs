// H.I.B Guard: the port the devices talk to (SPACE.md §23.2, §23.4). It runs as the system, so it does little: it opens sealed lines, reads
// short orders and hands them to the worker that sits on the screen. Who is kept out: GuardCrypto.cs. Here:
// - Nothing but the sealed line leads to input or pictures. There is no pipe, message or file of a program on this PC that does.
// - Only the device that drives moves anything, one at a time, the newest wins; the person at the PC ends it with Stop, for a minute.
// - Pictures leave only while it isn't the person's own desktop.
// - A line that says nothing for 15 seconds is closed, and every key and button it held is let go.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace HIB.Core.Guard;

/// <summary>The screen, keyboard and mouse as the guard needs them. On Windows a worker in the session at the monitor; in tests a stand-in.</summary>
public interface IGuardDesk
{
    GuardState State { get; }
    /// <summary>The state is another one. Any thread.</summary>
    event Action? Changed;
    /// <summary>A finished picture frame (<see cref="GuardPicture"/>). Any thread.</summary>
    event Action<byte[]>? Picture;
    /// <summary>Someone at the PC pressed Stop.</summary>
    event Action? Stopped;
    /// <summary>Carries it out, in the order they come. The desk has wiped its own copy of a text when it's done; the caller wipes his.</summary>
    void Do(GuardOrder order);
}

public sealed class GuardServerOptions
{
    public const int DefaultPort = 6997;
    public int Port { get; init; } = DefaultPort;
    public TimeSpan Handshake { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan Quiet { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan AfterStop { get; init; } = TimeSpan.FromSeconds(60);
    public Func<DateTime> Clock { get; init; } = () => DateTime.UtcNow;
    /// <summary>Tests: only this computer.</summary>
    public bool OnlyHere { get; init; }
}

public sealed class GuardServer : IDisposable
{
    public const int MostLines = 16, MostOrder = 16 * 1024;

    sealed class Session(GuardLine line, GuardDevice device) : IDisposable
    {
        public GuardLine Line => line;
        public GuardDevice Device => device;
        public readonly SemaphoreSlim Wake = new(0);
        public readonly CancellationTokenSource Over = new();
        public GuardOrder? See;
        public DateTime Refused = DateTime.MinValue;
        byte[]? _picture, _state;
        long _pong = -1;
        readonly System.Collections.Concurrent.ConcurrentQueue<byte[]> _answers = new();

        /// <summary>Something that must arrive, in order.</summary>
        public void Say(System.Text.Json.Nodes.JsonObject answer)
        {
            _answers.Enqueue(Encoding.UTF8.GetBytes(answer.ToJsonString()));
            Offer(null, null);
        }

        /// <summary>Only the newest of each waits: a slow line gets fewer, not later ones.</summary>
        public void Offer(byte[]? state, byte[]? picture, long pong = -1)
        {
            if (state is not null) Volatile.Write(ref _state, state);
            if (picture is not null) Volatile.Write(ref _picture, picture);
            if (pong >= 0) Interlocked.Exchange(ref _pong, pong);
            try { if (Wake.CurrentCount == 0) Wake.Release(); } catch (ObjectDisposedException) { }
        }

        public async Task WriteLoopAsync()
        {
            try
            {
                while (true)
                {
                    await Wake.WaitAsync(Over.Token).ConfigureAwait(false);
                    if (Interlocked.Exchange(ref _state, null) is { } s) await line.SendAsync(s, Over.Token).ConfigureAwait(false);
                    while (_answers.TryDequeue(out var answer)) await line.SendAsync(answer, Over.Token).ConfigureAwait(false);
                    if (Interlocked.Exchange(ref _pong, -1) is >= 0 and var n) await line.SendAsync(Encoding.ASCII.GetBytes($$"""{"t":"pong","n":{{n}}}"""), Over.Token).ConfigureAwait(false);
                    if (Interlocked.Exchange(ref _picture, null) is { } p) await line.SendAsync(p, Over.Token).ConfigureAwait(false);
                }
            }
            catch { Close(); }
        }

        public void Close() { try { Over.Cancel(); } catch (ObjectDisposedException) { } line.Dispose(); }
        public void Dispose() => Close();
    }

    readonly GuardBook _book;
    readonly IGuardDesk _desk;
    readonly GuardServerOptions _options;
    readonly GuardDoor _door = new();
    readonly object _gate = new();
    readonly List<Session> _sessions = [];
    readonly CancellationTokenSource _cts = new();
    TcpListener? _listener;
    Session? _driver;
    DateTime _refuseUntil = DateTime.MinValue;
    bool _seeing;

    public GuardServer(GuardBook book, IGuardDesk desk, GuardServerOptions? options = null)
    {
        (_book, _desk, _options) = (book, desk, options ?? new());
        _was = desk.State;
        desk.Changed += OnDesk;
        desk.Picture += OnPicture;
        desk.Stopped += Stop;
        book.Changed += OnBook;
    }

    /// <summary>Written down without keys, text or how long a text was.</summary>
    public event Action<string>? Log;
    /// <summary>Someone else drives, or nobody; or only the guard reaches what's in front now, or not any more. Any thread.</summary>
    public event Action? DriverChanged;
    GuardState _was;

    /// <summary>§23.5: unlocking with the phone's fingerprint, or null where that isn't possible.</summary>
    public GuardUnlock? Unlock { get; init; }
    /// <summary>How long a typed password may take to open the PC.</summary>
    public TimeSpan OpensWithin { get; init; } = TimeSpan.FromSeconds(12);

    public int Port { get; private set; }
    public string? Driver { get { lock (_gate) return _driver?.Device.Name; } }
    public int Lines { get { lock (_gate) return _sessions.Count; } }

    public void Start()
    {
        TcpListener listener;
        if (_options.OnlyHere) listener = new(IPAddress.Loopback, _options.Port);
        else if (Socket.OSSupportsIPv6)
        {
            listener = new(IPAddress.IPv6Any, _options.Port);
            listener.Server.DualMode = true;
        }
        else listener = new(IPAddress.Any, _options.Port);
        // Nobody else may sit on this port beside the guard and take its calls.
        if (OperatingSystem.IsWindows()) listener.ExclusiveAddressUse = true;
        listener.Start(16);
        _listener = listener;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = AcceptAsync(listener);
    }

    async Task AcceptAsync(TcpListener listener)
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { return; }
            catch (SocketException) { await Task.Delay(200).ConfigureAwait(false); continue; }
            var house = client.Client.RemoteEndPoint is IPEndPoint from ? GuardDoor.House(from.Address) : "";
            if (!_door.Knock(house, _options.Clock())) { client.Dispose(); continue; }
            _ = Task.Run(() => ServeAsync(client, house));
        }
    }

    async Task ServeAsync(TcpClient client, string house)
    {
        using var _ = client;
        GuardLine? line = null;
        try
        {
            client.NoDelay = true;
            using var soon = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            soon.CancelAfter(_options.Handshake);
            line = await GuardLine.AcceptAsync(client.GetStream(), _book.Key, id => _book.Get(id)?.Key, soon.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is System.IO.IOException or OperationCanceledException or CryptographicException or SocketException or ObjectDisposedException) { }
        finally
        {
            // Not which device it said it was: that is somebody's word.
            if (_door.Left(house, line is not null, _options.Clock())) Write($"{GuardDoor.Failures} devices from one address weren't allowed: silence for {GuardDoor.Silence.TotalSeconds:0} s");
        }
        if (line is null) return;

        // It may have been removed while it knocked.
        if (_book.Get(line.Device) is not { } device) { line.Dispose(); return; }
        using var session = new Session(line, device);
        lock (_gate)
        {
            if (_sessions.Count >= MostLines || _cts.IsCancellationRequested) return;
            _sessions.Add(session);
        }
        Write($"{device.Name} is on the line");
        var writer = session.WriteLoopAsync();
        try
        {
            session.Offer(StateFor(session), null);
            await ReadAsync(session).ConfigureAwait(false);
        }
        catch (Exception e) when (e is System.IO.IOException or OperationCanceledException or ObjectDisposedException or SocketException or CryptographicException) { }
        finally
        {
            lock (_gate) _sessions.Remove(session);
            Drive(session, false);
            See();
            session.Close();
            Write($"{device.Name} left the line");
        }
        await writer.ConfigureAwait(false);
    }

    async Task ReadAsync(Session s)
    {
        while (true)
        {
            using var quiet = CancellationTokenSource.CreateLinkedTokenSource(s.Over.Token);
            quiet.CancelAfter(_options.Quiet);
            var frame = await s.Line.ReceiveAsync(quiet.Token, MostOrder).ConfigureAwait(false);
            if (frame is null) return;
            GuardOrder? order;
            try { order = GuardOrder.Read(frame); }
            finally { CryptographicOperations.ZeroMemory(frame); }
            if (order is null) continue; // newer devices may say more than this guard knows
            try { Take(s, order); }
            finally { order.Wipe(); }
        }
    }

    void Take(Session s, GuardOrder order)
    {
        switch (order.Kind)
        {
            case GuardOrderKind.Ping: s.Offer(null, null, order.Code); break;
            case GuardOrderKind.Drive: Drive(s, order.On); break;
            case GuardOrderKind.See:
                s.See = order.On ? new() { Kind = GuardOrderKind.See, On = true, Code = order.Code, Text = (char[])order.Text.Clone() } : null;
                See();
                break;
            case GuardOrderKind.UnlockEnroll:
                var enrolled = Unlock?.Enrol(s.Device.Id, order.Proof) ?? false;
                s.Say(new() { ["t"] = "unlockEnrollResult", ["ok"] = enrolled });
                Write($"{s.Device.Name} {(enrolled ? "may unlock with a fingerprint now" : "couldn't be set up for unlocking")}");
                break;
            case GuardOrderKind.UnlockRequest:
                var (nonce, why) = Unlock?.Ask(s.Device.Id, _desk.State) ?? (null, "notSetUp");
                if (nonce is null) Result(s, why); else s.Say(new() { ["t"] = "unlockChallenge", ["nonce"] = nonce });
                break;
            case GuardOrderKind.UnlockApprove: _ = Task.Run(() => OpenAsync(s, order.Nonce, order.Proof)); break;
            default:
                // Handed on under the lock: after Stop, or once another device drives, not one more key of this one gets through.
                lock (_gate)
                {
                    if (!order.IsHand) break;
                    if (ReferenceEquals(_driver, s)) { _desk.Do(order); break; }
                    // It thinks it drives: it hears that it doesn't, and may ask for it again.
                    if (_options.Clock() - s.Refused < TimeSpan.FromMilliseconds(300)) break;
                    s.Refused = _options.Clock();
                }
                s.Offer(StateFor(s), null);
                break;
        }
    }

    void Result(Session s, string? error)
    {
        s.Say(new() { ["t"] = "unlockResult", ["ok"] = error is null, ["error"] = error });
        Write(error is null ? $"{s.Device.Name} unlocked this PC" : $"{s.Device.Name} couldn't unlock this PC: {error}");
    }

    /// <summary>Types the kept password after a good signature, and looks whether the PC opened.</summary>
    async Task OpenAsync(Session s, string nonce, string signature)
    {
        if (Unlock is not { } unlock) { Result(s, "notSetUp"); return; }
        var (password, error) = unlock.Approve(s.Device.Id, nonce, signature, _desk.State);
        if (password is null) { Result(s, error); return; }
        var opened = false;
        try
        {
            // The driver's keys are let go first, and the worker types it in one piece: nothing of anybody else gets in between the letters.
            lock (_gate)
            {
                _desk.Do(new() { Kind = GuardOrderKind.LetGo });
                _desk.Do(new() { Kind = GuardOrderKind.Password, Text = password });
            }
            GuardUnlock.Wipe(password);
            var until = Environment.TickCount64 + (long)OpensWithin.TotalMilliseconds;
            while (!(opened = _desk.State.Desk == GuardState.AtUser) && Environment.TickCount64 < until) await Task.Delay(100, _cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        finally { GuardUnlock.Wipe(password); unlock.Done(opened); }
        Result(s, opened ? null : "wrongPassword");
        Tell();
    }

    void Drive(Session s, bool on)
    {
        string? line = null;
        lock (_gate)
        {
            var was = _driver;
            if (on)
            {
                if (_options.Clock() < _refuseUntil) { s.Offer(StateFor(s), null); return; }
                if (ReferenceEquals(was, s)) return;
                if (!_sessions.Contains(s)) return;
                _driver = s;
                line = $"{s.Device.Name} drives this PC";
            }
            else
            {
                if (!ReferenceEquals(was, s)) return;
                _driver = null;
                line = $"{s.Device.Name} stopped driving";
            }
            _desk.Do(new() { Kind = GuardOrderKind.LetGo });
            _desk.Do(new() { Kind = GuardOrderKind.Pill, On = on, Text = on ? s.Device.Name.ToCharArray() : [] });
        }
        Write(line);
        Tell();
        DriverChanged?.Invoke();
    }

    /// <summary>Stop: whoever drives is out, and nobody drives for a minute.</summary>
    public void Stop()
    {
        Session? driver;
        lock (_gate)
        {
            _refuseUntil = _options.Clock() + _options.AfterStop;
            driver = _driver;
        }
        Write("Stop was pressed at the PC");
        if (driver is not null) Drive(driver, false); else Tell();
        _ = Task.Delay(_options.AfterStop + TimeSpan.FromMilliseconds(50), _cts.Token).ContinueWith(t => { if (!t.IsCanceled) Tell(); }, TaskScheduler.Default);
    }

    void OnBook()
    {
        List<Session> gone;
        lock (_gate) gone = _sessions.Where(s => _book.Get(s.Device.Id) is not { } d || !d.Key.AsSpan().SequenceEqual(s.Device.Key)).ToList();
        foreach (var s in gone) { Drive(s, false); s.Close(); }
    }

    byte[] StateFor(Session s)
    {
        bool drives, stopped;
        lock (_gate) (drives, stopped) = (ReferenceEquals(_driver, s), _options.Clock() < _refuseUntil);
        return _desk.State.ToWire(Unlock?.Device == s.Device.Id, drives ? "on" : stopped ? "stopped" : "off");
    }

    /// <summary>What was held down on one desktop isn't held on the next: its "up" may come over H.I.B's ordinary link.</summary>
    void OnDesk()
    {
        bool other;
        lock (_gate)
        {
            var now = _desk.State;
            other = now.OnlyGuard != _was.OnlyGuard;
            if (now.Desk != _was.Desk && _driver is not null) _desk.Do(new() { Kind = GuardOrderKind.LetGo });
            _was = now;
        }
        Tell();
        if (other) DriverChanged?.Invoke();
    }

    /// <summary>Everybody hears how it stands now.</summary>
    public void Tell()
    {
        List<Session> all;
        lock (_gate) all = [.. _sessions];
        foreach (var s in all) s.Offer(StateFor(s), null);
    }

    /// <summary>What the worker takes pictures of: what was asked for last.</summary>
    void See()
    {
        lock (_gate)
        {
            var want = _sessions.LastOrDefault(s => s.See is not null)?.See;
            if (want is null && !_seeing) return;
            _seeing = want is not null;
            _desk.Do(want ?? new() { Kind = GuardOrderKind.See });
        }
    }

    void OnPicture(byte[] frame)
    {
        if (!_desk.State.CanBeSeen) return;
        List<Session> watching;
        lock (_gate) watching = _sessions.Where(s => s.See is not null).ToList();
        foreach (var s in watching) s.Offer(null, frame);
    }

    void Write(string line) { try { Log?.Invoke(line); } catch { } }

    public void Dispose()
    {
        _cts.Cancel();
        _desk.Changed -= OnDesk;
        _desk.Picture -= OnPicture;
        _desk.Stopped -= Stop;
        _book.Changed -= OnBook;
        try { _listener?.Stop(); } catch { }
        List<Session> all;
        lock (_gate) all = [.. _sessions];
        foreach (var s in all) s.Close();
    }
}
