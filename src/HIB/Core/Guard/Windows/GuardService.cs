// H.I.B Guard as a Windows service (SPACE.md §23.1). It runs as the system in the session nobody sees, holds the keys and the port, and
// keeps one worker on the session at the monitor: also while nobody is signed in, and after someone else signs in. The worker gets its
// orders through a pipe that only the two of them hold (its handles are given to it, it has no name), and ends with the service.
using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HIB.Features;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace HIB.Core.Guard.Windows;

[SupportedOSPlatform("windows")]
public static unsafe class GuardService
{
    static readonly ManualResetEvent Ending = new(false);
    static readonly AutoResetEvent SessionMoved = new(false);
    static nint s_handle;
    static uint s_state = GuardNative.StartPending;

    /// <summary><c>HIB-Guard.exe --guard</c>, started by Windows. Started by hand it does nothing.</summary>
    public static int Run()
    {
        Harden();
        fixed (char* name = GuardPlaces.Service)
        {
            var table = stackalloc GuardNative.ServiceTableEntry[2];
            table[0] = new() { Name = name, Main = &ServiceMain };
            table[1] = default;
            return GuardNative.StartServiceCtrlDispatcherW(table) ? 0 : 1;
        }
    }

    /// <summary>A crash of the guard leaves no picture of its memory: typed text could be in it.</summary>
    internal static void Harden()
    {
        GuardNative.SetErrorMode(0x8003 /* no boxes, no crash dialog */);
        try { GuardNative.WerSetFlags(0x1 | 0x20 /* no heap in a report, no window */); } catch { }
    }

    [UnmanagedCallersOnly]
    static void ServiceMain(uint count, char** args)
    {
        s_handle = GuardNative.RegisterServiceCtrlHandlerExW(GuardPlaces.Service, &Control, null);
        if (s_handle == 0) return;
        Say(GuardNative.StartPending);
        uint code = 0;
        using var file = new RollingLogFile(GuardPlaces.Log, 512 * 1024);
        void Log(string line) => file.Write("guard", line);
        try { Serve(Log); }
        catch (Exception e)
        {
            // Where it went wrong, not what it was handling.
            Log($"ended by {e.GetType().Name} at {e.StackTrace}");
            code = 1;
        }
        Say(GuardNative.Stopped, code);
    }

    static void Serve(Action<string> log)
    {
        if (ManagedPc.Now())
        {
            log("this PC is managed by an organisation: the guard doesn't run here");
            return;
        }
        using var book = new GuardBook(new FileVault(GuardPlaces.Keys));
        using var desk = new WorkerDesk(log, SessionMoved);
        var unlock = new GuardUnlock(new FileVault(GuardPlaces.Keys));
        using var server = new GuardServer(book, desk) { Unlock = unlock };
        server.Log += log;
        unlock.Changed += server.Tell;
        using var ends = new LocalEnds(book, server, desk, unlock, log);
        server.Start();
        ends.Start();
        desk.Start();
        log($"H.I.B Guard {Install.InstallLayout.AppVersion} is on, {book.Devices.Count} device(s) allowed");
        Say(GuardNative.Running);
        while (!Ending.WaitOne(TimeSpan.FromMinutes(10)))
        {
            if (!ManagedPc.Now()) continue;
            log("this PC is managed by an organisation now: the guard ends");
            break;
        }
        Say(GuardNative.StopPending);
        log("H.I.B Guard is off");
    }

    static void Say(uint state, uint code = 0)
    {
        s_state = state;
        var s = new GuardNative.ServiceStatus
        {
            Type = 0x10 /* its own process */, State = state, Win32Exit = code == 0 ? 0 : 1066u, ServiceExit = code,
            Accepts = state == GuardNative.Running ? 0x1u | 0x4 | 0x80 /* stop, shutdown, session change */ : 0, WaitHint = 20000,
        };
        GuardNative.SetServiceStatus(s_handle, &s);
    }

    [UnmanagedCallersOnly]
    static uint Control(uint control, uint kind, void* data, void* context)
    {
        switch (control)
        {
            case 1: case 5: Say(GuardNative.StopPending); Ending.Set(); return 0;
            case 0xE: SessionMoved.Set(); return 0;
            case 4: Say(s_state); return 0;
            default: return 120; // not known here
        }
    }
}

/// <summary>The two local pipes, tied to the running guard.</summary>
[SupportedOSPlatform("windows")]
sealed class LocalEnds : IDisposable
{
    readonly GuardLocal _local;
    readonly GuardServer _server;
    readonly GuardBook _book;
    readonly Action<string> _log;
    readonly CancellationTokenSource _cts = new();
    event Action? Changed;

    public LocalEnds(GuardBook book, GuardServer server, IGuardDesk desk, GuardUnlock unlock, Action<string> log)
    {
        (_book, _server, _log) = (book, server, log);
        _local = new(book, new(book), Install.InstallLayout.AppVersion) 
        {
            Driver = () => server.Driver, OnlyGuard = () => desk.State.OnlyGuard, Unlock = unlock, User = () => desk.State.User, RightPassword = p => SignedIn.Check(p, desk.State.User), Stop = server.Stop, Log = log,
        };
        unlock.Changed += Tell;
        server.DriverChanged += Tell;
        book.Changed += Tell;
    }

    void Tell() => Changed?.Invoke();

    public void Start()
    {
        _ = GuardPipes.ServeAsync(GuardPipes.Open, OpenAsync, _log, _cts.Token);
        _ = GuardPipes.ServeAsync(GuardPipes.Admin, AdminAsync, _log, _cts.Token);
    }

    /// <summary>Tells the state once and on every change; hears Stop.</summary>
    async Task OpenAsync(Stream pipe, CancellationToken ct)
    {
        using var writing = new SemaphoreSlim(1, 1);
        async Task Say(System.Text.Json.Nodes.JsonObject o)
        {
            await writing.WaitAsync(ct).ConfigureAwait(false);
            try { await GuardTalk.SayAsync(pipe, o, ct).ConfigureAwait(false); }
            finally { writing.Release(); }
        }
        void OnChange() => _ = Task.Run(async () => { try { await Say(_local.Status()).ConfigureAwait(false); } catch { } }, CancellationToken.None);
        Changed += OnChange;
        try
        {
            await Say(_local.Status()).ConfigureAwait(false);
            while (await GuardTalk.HearAsync(pipe, ct).ConfigureAwait(false) is { } m)
                if (_local.FromAnyone(m) is { } answer) await Say(answer).ConfigureAwait(false);
        }
        finally { Changed -= OnChange; }
    }

    async Task AdminAsync(Stream pipe, CancellationToken ct)
    {
        while (await GuardFrames.ReadAsync(pipe, GuardPipes.MostMessage, ct).ConfigureAwait(false) is { Length: > 0 } body)
        {
            System.Text.Json.Nodes.JsonObject answer;
            if (body[0] == 'P')
            {
                var said = GuardTalk.ReadPassword(body);
                CryptographicOperations.ZeroMemory(body);
                if (said is not { } p) return;
                answer = _local.TakePassword(p.Device, p.Computer, p.Password);
            }
            else if (GuardLocal.Parse(body) is { } m) answer = _local.FromAdmin(m);
            else return;
            await GuardTalk.SayAsync(pipe, answer, ct).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _server.DriverChanged -= Tell;
        _book.Changed -= Tell;
    }
}

/// <summary>What the worker and the service say to each other: u32 length ‖ body.</summary>
static class WorkerTalk
{
    public const byte State = (byte)'{', Picture = GuardPicture.Mark, Stop = 2, Line = 3;

    public static void Write(Stream to, ReadOnlySpan<byte> body)
    {
        Span<byte> head = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(head, (uint)body.Length);
        to.Write(head);
        to.Write(body);
        to.Flush();
    }

    public static byte[]? Read(Stream from)
    {
        var head = new byte[4];
        if (from.ReadAtLeast(head, 4, false) < 4) return null;
        var length = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(head);
        if (length is 0 or > GuardFrames.MaxBody) return null;
        var body = new byte[length];
        return from.ReadAtLeast(body, body.Length, false) < body.Length ? null : body;
    }
}

/// <summary>The person who is signed in at the monitor.</summary>
[SupportedOSPlatform("windows")]
static unsafe class SignedIn
{
    /// <summary>Their name when this is their Windows password, else null. Also asks Windows to offer them the password box first at the lock screen.</summary>
    public static string? Check(char[] password, string user)
    {
        if (user.Length == 0) return null;
        if (!GuardNative.WTSQueryUserToken(GuardNative.WTSGetActiveConsoleSessionId(), out var mine)) return null;
        try
        {
            var word = new char[password.Length + 1];
            try
            {
                password.CopyTo(word, 0);
                fixed (char* w = word)
                {
                    // As if signing in over the network: no session, no profile. "." is this PC.
                    if (!GuardNative.LogonUserW(user, ".", w, 3 /* NETWORK */, 0, out var token)) return null;
                    try
                    {
                        using var his = new System.Security.Principal.WindowsIdentity(token);
                        using var at = new System.Security.Principal.WindowsIdentity(mine);
                        if (his.User is not { } sid || sid != at.User) return null;
                        PasswordFirst(sid.Value);
                        return user;
                    }
                    finally { GuardNative.CloseHandle(token); }
                }
            }
            finally { GuardUnlock.Wipe(word); }
        }
        finally { GuardNative.CloseHandle(mine); }
    }

    const string Tiles = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\LogonUI\UserTile", PasswordBox = "{60B78E88-EAD8-445C-9CFD-0B87F74EA6CD}";

    /// <summary>Windows remembers which way each person signed in last and shows that first; a password typed into the PIN box would be a wrong PIN.</summary>
    public static void PasswordFirst(string sid)
    {
        try { using var tiles = Registry.LocalMachine.CreateSubKey(Tiles); tiles.SetValue(sid, PasswordBox); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { }
    }

    /// <summary>The same for whoever is at the monitor now, right before typing.</summary>
    public static void PasswordFirst()
    {
        if (!GuardNative.WTSQueryUserToken(GuardNative.WTSGetActiveConsoleSessionId(), out var token)) return;
        try { using var at = new System.Security.Principal.WindowsIdentity(token); if (at.User is { } sid) PasswordFirst(sid.Value); }
        finally { GuardNative.CloseHandle(token); }
    }
}

/// <summary>"Press Ctrl+Alt+Delete to unlock".</summary>
[SupportedOSPlatform("windows")]
static class CtrlAltDel
{
    public const string Policies = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";

    /// <summary>Set by a policy; when nothing is set, only a server asks.</summary>
    public static bool IsAsked()
    {
        try
        {
            using var policy = Registry.LocalMachine.OpenSubKey(Policies);
            if (policy?.GetValue("DisableCAD") is int set) return set == 0;
            using var product = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ProductOptions");
            return product?.GetValue("ProductType") is string type && type != "WinNT";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }
}

/// <summary>The screen, keyboard and mouse through the worker; starts it anew when it ends or another session comes to the monitor.</summary>
[SupportedOSPlatform("windows")]
sealed unsafe class WorkerDesk(Action<string> log, AutoResetEvent moved) : IGuardDesk, IDisposable
{
    sealed class Worker
    {
        public nint Process, Job;
        public uint Session;
        public required FileStream To, From;
        public readonly BlockingCollection<byte[]> Orders = new();
        public volatile bool Gone;
    }

    readonly object _gate = new();
    Worker? _now;
    GuardOrder? _see, _pill;
    GuardState _state = GuardState.Unknown;
    volatile bool _over;
    Thread? _keeper;

    public GuardState State => _state;
    public event Action? Changed;
    public event Action<byte[]>? Picture;
    public event Action? Stopped;

    public void Start()
    {
        _keeper = new Thread(Keep) { IsBackground = true, Name = "Guard keeper" };
        _keeper.Start();
        // The first state is worth a moment, so a device that calls at once hears the truth.
        for (var i = 0; i < 40 && ReferenceEquals(_state, GuardState.Unknown); i++) Thread.Sleep(100);
    }

    public void Do(GuardOrder order)
    {
        if (order.Kind == GuardOrderKind.Cad) { _ = Task.Run(SecureAttention); return; }
        // Some PCs show nothing to type into before it.
        if (order.Kind == GuardOrderKind.WakeScreen && _state.WantsCad) _ = Task.Run(SecureAttention);
        if (order.Kind == GuardOrderKind.Password)
        {
            SignedIn.PasswordFirst();
            if (_state.WantsCad) SecureAttention();
        }
        lock (_gate)
        {
            if (order.Kind == GuardOrderKind.See) _see = order;
            if (order.Kind == GuardOrderKind.Pill) _pill = order;
            if (_now is not { Gone: false } w) return;
            // A worker that hangs would let them pile up, and then do them all at once.
            if (w.Orders.Count > 2000) { w.Gone = true; GuardNative.TerminateProcess(w.Process, 1); return; }
            w.Orders.Add(order.ToWorker());
        }
    }

    // ---- Ctrl+Alt+Del ----

    /// <summary>Only at the lock or sign-in screen.</summary>
    void SecureAttention()
    {
        try
        {
            if (_state.Desk is not (GuardState.AtLock or GuardState.AtSignIn)) return;
            using var key = Registry.LocalMachine.OpenSubKey(CtrlAltDel.Policies, true);
            if (key is null) return;
            // Windows lets services send it only when this value says so: for the moment of the call, then it's what it was. Set-up changes nothing.
            var was = key.GetValue("SoftwareSASGeneration");
            if (was is not (1 or 3)) key.SetValue("SoftwareSASGeneration", 1, RegistryValueKind.DWord);
            try { GuardNative.SendSAS(false); Thread.Sleep(300); }
            finally
            {
                log("Ctrl+Alt+Del was sent");
                if (was is null) key.DeleteValue("SoftwareSASGeneration", false);
                else if (was is not (1 or 3)) key.SetValue("SoftwareSASGeneration", was);
            }
        }
        catch (Exception e) { log("Ctrl+Alt+Del: " + e.GetType().Name); }
    }

    // ---- the worker ----

    void Keep()
    {
        var failures = 0;
        while (!_over)
        {
            var session = GuardNative.WTSGetActiveConsoleSessionId();
            var w = _now;
            if (w is not null && (w.Gone || w.Session != session))
            {
                End(w);
                Set(GuardState.Unknown);
                w = null;
            }
            if (w is null && session != 0xFFFFFFFF)
            {
                try
                {
                    var begun = Environment.TickCount64;
                    Begin(session);
                    log($"watching session {session}");
                    // Wait while it lives; one that ends at once isn't started again and again without a pause.
                    while (!_over && _now is { Gone: false } now && GuardNative.WTSGetActiveConsoleSessionId() == now.Session) moved.WaitOne(1000);
                    failures = Environment.TickCount64 - begun < 5000 ? failures + 1 : 0;
                }
                catch (Exception e) when (e is Win32Exception or IOException) { log($"the worker didn't start: {e.GetType().Name} {(e as Win32Exception)?.NativeErrorCode}"); failures++; }
                if (failures > 0) moved.WaitOne(TimeSpan.FromSeconds(Math.Min(30, failures * 2)));
            }
            else moved.WaitOne(1000);
        }
        if (_now is { } last) End(last);
    }

    void Set(GuardState state)
    {
        if (_state.Same(state)) return;
        _state = state;
        Changed?.Invoke();
    }

    void Begin(uint session)
    {
        nint inRead = 0, inWrite = 0, outRead = 0, outWrite = 0, own = 0, token = 0, list = 0;
        try
        {
            if (!GuardNative.CreatePipe(out inRead, out inWrite, null, 64 * 1024) || !GuardNative.CreatePipe(out outRead, out outWrite, null, 1024 * 1024)) throw new Win32Exception();
            // The worker's two ends and nothing else are handed down.
            foreach (var h in new[] { inRead, outWrite }) if (!GuardNative.SetHandleInformation(h, 1, 1)) throw new Win32Exception();

            // The system's own token, moved to the session at the monitor.
            if (!GuardNative.OpenProcessToken(GuardNative.GetCurrentProcess(), 0x2 | 0x8 /* DUPLICATE | QUERY */, out own)) throw new Win32Exception();
            if (!GuardNative.DuplicateTokenEx(own, 0x02000000 /* MAXIMUM_ALLOWED */, null, 2, 1 /* primary */, out token)) throw new Win32Exception();
            if (!GuardNative.SetTokenInformation(token, 12 /* TokenSessionId */, &session, 4)) throw new Win32Exception();

            nuint size = 0;
            GuardNative.InitializeProcThreadAttributeList(0, 1, 0, ref size);
            list = Marshal.AllocHGlobal((nint)size);
            if (!GuardNative.InitializeProcThreadAttributeList(list, 1, 0, ref size)) throw new Win32Exception();
            var handles = stackalloc nint[2] { inRead, outWrite };
            if (!GuardNative.UpdateProcThreadAttribute(list, 0, 0x00020002 /* HANDLE_LIST */, handles, (nuint)(2 * sizeof(nint)), 0, 0)) throw new Win32Exception();

            GuardNative.ProcessInformation info;
            var command = $"\"{GuardPlaces.Exe}\" {GuardEntry.WorkerFlag} {inRead} {outWrite}\0".ToCharArray();
            fixed (char* exe = GuardPlaces.Exe)
            fixed (char* line = command)
            fixed (char* desktop = @"winsta0\default")
            fixed (char* folder = GuardPlaces.Folder)
            {
                var start = new GuardNative.StartupInfoEx { Attributes = list };
                start.Info.Size = (uint)sizeof(GuardNative.StartupInfoEx);
                start.Info.Desktop = desktop;
                // It takes over the service's own surroundings (where to unpack, no diagnostics), which only an administrator can change.
                const uint suspended = 0x4, extended = 0x00080000, noWindow = 0x08000000;
                if (!GuardNative.CreateProcessAsUserW(token, exe, line, null, null, true, suspended | extended | noWindow, null, folder, &start, &info)) throw new Win32Exception();
            }
            // Ends with the service, whatever happens to the service.
            var job = GuardNative.CreateJobObjectW(null, null);
            var limits = new GuardNative.JobLimits { Flags = 0x2000 /* KILL_ON_JOB_CLOSE */ };
            if (job == 0 || !GuardNative.SetInformationJobObject(job, 9, &limits, (uint)sizeof(GuardNative.JobLimits)) || !GuardNative.AssignProcessToJobObject(job, info.Process))
            {
                var error = new Win32Exception();
                GuardNative.TerminateProcess(info.Process, 1);
                GuardNative.CloseHandle(info.Thread); GuardNative.CloseHandle(info.Process);
                if (job != 0) GuardNative.CloseHandle(job);
                throw error;
            }
            GuardNative.ResumeThread(info.Thread);
            GuardNative.CloseHandle(info.Thread);
            var w = new Worker
            {
                Process = info.Process, Job = job, Session = session,
                To = new(new SafeFileHandle(inWrite, true), FileAccess.Write, 0), From = new(new SafeFileHandle(outRead, true), FileAccess.Read, 0),
            };
            inWrite = outRead = 0;
            lock (_gate)
            {
                _now = w;
                if (_see is { On: true } see) w.Orders.Add(see.ToWorker());
                if (_pill is { On: true } pill) w.Orders.Add(pill.ToWorker());
            }
            new Thread(() => Send(w)) { IsBackground = true, Name = "Guard to worker", Priority = ThreadPriority.AboveNormal }.Start();
            new Thread(() => Hear(w)) { IsBackground = true, Name = "Guard from worker" }.Start();
        }
        finally
        {
            foreach (var h in new[] { inRead, inWrite, outRead, outWrite, own, token }) if (h != 0) GuardNative.CloseHandle(h);
            if (list != 0) { GuardNative.DeleteProcThreadAttributeList(list); Marshal.FreeHGlobal(list); }
        }
    }

    static void Send(Worker w)
    {
        try
        {
            foreach (var body in w.Orders.GetConsumingEnumerable())
                try { WorkerTalk.Write(w.To, body); } finally { CryptographicOperations.ZeroMemory(body); }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { w.Gone = true; }
    }

    void Hear(Worker w)
    {
        try
        {
            while (WorkerTalk.Read(w.From) is { } body)
            {
                if (!ReferenceEquals(w, _now)) break;
                switch (body[0])
                {
                    case WorkerTalk.State: if (GuardState.Read(body) is { } s) Set(s); break;
                    case WorkerTalk.Picture: Picture?.Invoke(body); break;
                    case WorkerTalk.Stop: Stopped?.Invoke(); break;
                    case WorkerTalk.Line: log(Encoding.UTF8.GetString(body.AsSpan(1))); break;
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        w.Gone = true;
        moved.Set();
    }

    void End(Worker w)
    {
        lock (_gate) if (ReferenceEquals(_now, w)) _now = null;
        w.Orders.CompleteAdding();
        try { w.To.Dispose(); } catch (IOException) { }
        // It lets go of every key when its pipe closes; a moment for that.
        if (GuardNative.WaitForSingleObject(w.Process, 1500) != 0) GuardNative.TerminateProcess(w.Process, 1);
        GuardNative.CloseHandle(w.Process);
        GuardNative.CloseHandle(w.Job);
        try { w.From.Dispose(); } catch (IOException) { }
    }

    public void Dispose()
    {
        _over = true;
        moved.Set();
        _keeper?.Join(TimeSpan.FromSeconds(5));
    }
}
