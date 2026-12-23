// H.I.B Guard's worker (SPACE.md §23.1): the system, on the session at the monitor. Windows keeps the lock screen, sign-in and "allow this
// app?" on a desktop of their own; the one that has the keyboard now is the "input desktop", and every thread here moves to it before it
// presses, looks or answers. Orders come from the service only, through a pipe without a name. Started any other way it ends at once,
// and it wouldn't be the system then: whoever starts it only gets what they could do anyway.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using HIB.Core.Platform;
using HIB.Core.Remote;
using HIB.Core.Roam;
using Microsoft.Win32.SafeHandles;

namespace HIB.Core.Guard.Windows;

[SupportedOSPlatform("windows")]
static unsafe class GuardWorker
{
    public static int Run(string[] args)
    {
        GuardService.Harden();
        if (args.Length != 3 || !nint.TryParse(args[1], out var read) || !nint.TryParse(args[2], out var write) || read <= 0 || write <= 0) return 1;
        FileStream from, to;
        try { (from, to) = (new(new SafeFileHandle(read, true), FileAccess.Read, 0), new(new SafeFileHandle(write, true), FileAccess.Write, 0)); }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return 1; }
        GuardNative.SetProcessDpiAwarenessContext(-4); // real pixels on every monitor

        var gate = new object();
        void Tell(byte[] body) { try { lock (gate) WorkerTalk.Write(to, body); } catch (Exception e) when (e is IOException or ObjectDisposedException) { Environment.Exit(0); } }
        void Log(string line) => Tell([WorkerTalk.Line, .. Encoding.UTF8.GetBytes(line)]);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log($"the worker stopped: {e.ExceptionObject.GetType().Name} at {(e.ExceptionObject as Exception)?.StackTrace}");

        var look = new Look(Tell);
        var hands = new Hands(look, Log);
        var eyes = new Eyes(look, Tell, Log);
        var pill = new Pill(look, () => Tell([WorkerTalk.Stop]));
        try
        {
            while (WorkerTalk.Read(from) is { } body)
            {
                GuardOrder? order;
                try { order = GuardOrder.FromService(body); } finally { CryptographicOperations.ZeroMemory(body); }
                switch (order?.Kind)
                {
                    case null: break;
                    case GuardOrderKind.See: eyes.Want(order.On ? order : null); break;
                    case GuardOrderKind.Pill: pill.Show(order.On ? new string(order.Text) : null); break;
                    default: hands.Do(order); break;
                }
            }
        }
        catch (IOException) { }
        hands.End();
        return 0;
    }
}

/// <summary>A thread that goes where the keyboard is. The thread must have no windows and no hooks.</summary>
[SupportedOSPlatform("windows")]
sealed unsafe class InputDesktop
{
    nint _here;
    public string Name { get; private set; } = "";

    /// <summary>Moves this thread to the desktop that has the keyboard now. False: for the moment there is none.</summary>
    public bool Follow()
    {
        var desktop = GuardNative.OpenInputDesktop(0, false, 0x10000000 /* GENERIC_ALL */);
        if (desktop == 0) return false;
        var name = NameOf(desktop);
        if (name == Name) { GuardNative.CloseDesktop(desktop); return true; }
        if (!GuardNative.SetThreadDesktop(desktop)) { GuardNative.CloseDesktop(desktop); return false; }
        if (_here != 0) GuardNative.CloseDesktop(_here);
        (_here, Name) = (desktop, name);
        return true;
    }

    /// <summary>The name of the desktop with the keyboard, without going there.</summary>
    public static string? Now()
    {
        var desktop = GuardNative.OpenInputDesktop(0, false, 0x1 /* READOBJECTS */);
        if (desktop == 0) return null;
        try { return NameOf(desktop); } finally { GuardNative.CloseDesktop(desktop); }
    }

    static string NameOf(nint desktop)
    {
        var name = stackalloc char[128];
        return GuardNative.GetUserObjectInformationW(desktop, 2 /* UOI_NAME */, name, 254, out _) ? new string(name) : "";
    }
}

/// <summary>Looks a few times a second whose desktop it is, who is signed in, which monitors there are; tells the service what changed.</summary>
[SupportedOSPlatform("windows")]
sealed unsafe class Look
{
    readonly Action<byte[]> _tell;
    readonly uint _session;
    GuardState? _told;
    volatile IReadOnlyList<RoamDisplay> _displays = [];
    (string Key, IReadOnlyList<MonitorDetails> Details) _details = ("", []);

    public IReadOnlyList<RoamDisplay> Displays => _displays;
    public GuardState State { get; private set; } = GuardState.Unknown;

    public Look(Action<byte[]> tell)
    {
        _tell = tell;
        GuardNative.ProcessIdToSessionId(GuardNative.GetCurrentProcessId(), out _session);
        new Thread(Watch) { IsBackground = true, Name = "Guard look" }.Start();
    }

    void Watch()
    {
        while (true)
        {
            _displays = Monitors();
            var now = Now();
            if (_told is null || !_told.Same(now))
            {
                (State, _told) = (now, now);
                _tell(now.ToWire(false, "off"));
            }
            Thread.Sleep(150);
        }
    }

    GuardState Now()
    {
        var user = SessionText(5 /* WTSUserName */);
        var screens = _displays.Select(d => new GuardScreen(d.Id, d.Dips.X, d.Dips.Y, d.Dips.W, d.Dips.H, d.Primary)).ToList();
        var desktop = InputDesktop.Now();
        string desk;
        if (user.Length == 0) desk = GuardState.AtSignIn;
        else if (Locked()) desk = GuardState.AtLock;
        else if (desktop is null or "Default") desk = GuardState.AtUser;
        else desk = Asks() ? GuardState.AtUac : GuardState.AtLock; // the Ctrl+Alt+Del page, or on the way to the lock screen
        return new(desk, desk == GuardState.AtUser && AdminInFront(), user, screens) { WantsCad = desk is GuardState.AtLock or GuardState.AtSignIn && CtrlAltDel.IsAsked() };
    }

    string SessionText(int kind)
    {
        if (!GuardNative.WTSQuerySessionInformationW(0, _session, kind, out var buffer, out _)) return "";
        try { return new string((char*)buffer); } finally { GuardNative.WTSFreeMemory(buffer); }
    }

    bool Locked()
    {
        if (!GuardNative.WTSQuerySessionInformationW(0, _session, 25 /* WTSSessionInfoEx */, out var buffer, out var bytes)) return false;
        // Level @0; then, on an 8-byte line, SessionId @8, SessionState @12, SessionFlags @16: 0 is locked.
        try { return bytes >= 20 && *(uint*)buffer == 1 && *(int*)((byte*)buffer + 16) == 0; } finally { GuardNative.WTSFreeMemory(buffer); }
    }

    /// <summary>"Allow this app?" is on screen: Windows' consent.exe runs in this session.</summary>
    bool Asks()
    {
        var any = false;
        foreach (var p in Process.GetProcessesByName("consent")) using (p) try { any |= p.SessionId == (int)_session; } catch (InvalidOperationException) { }
        return any;
    }

    /// <summary>The window in front belongs to a program Windows shields from normal ones.</summary>
    static bool AdminInFront()
    {
        var window = GuardNative.GetForegroundWindow();
        if (window == 0) return false;
        GuardNative.GetWindowThreadProcessId(window, out var pid);
        return pid != 0 && GuardNative.Integrity(pid) is >= 0x3000;
    }

    [ThreadStatic] static List<nint>? t_monitors;
    [UnmanagedCallersOnly] static int Each(nint monitor, nint dc, GuardNative.Rect* area, nint data) { t_monitors!.Add(monitor); return 1; }

    /// <summary>The monitors under the ids and in the points H.I.B uses for them (§7.1).</summary>
    IReadOnlyList<RoamDisplay> Monitors()
    {
        t_monitors = [];
        GuardNative.EnumDisplayMonitors(0, 0, &Each, 0);
        var found = new List<(string Gdi, GuardNative.Rect Area, double Scale, bool Main)>();
        foreach (var m in t_monitors)
        {
            var info = new GuardNative.MonitorInfo { Size = (uint)sizeof(GuardNative.MonitorInfo) };
            if (!GuardNative.GetMonitorInfoW(m, &info)) continue;
            var scale = GuardNative.GetDpiForMonitor(m, 0, out var dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1;
            found.Add((new string(info.Device), info.Monitor, scale, (info.Flags & 1) != 0));
        }
        var key = string.Join("|", found.Select(f => $"{f.Gdi} {f.Area.L},{f.Area.T},{f.Area.R},{f.Area.B}"));
        if (key != _details.Key) _details = (key, MonitorDetailsProvider.Query());
        var used = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<RoamDisplay>();
        foreach (var f in found)
        {
            var name = _details.Details.FirstOrDefault(d => string.Equals(d.GdiName, f.Gdi, StringComparison.OrdinalIgnoreCase))?.FriendlyName is { Length: > 0 } friendly ? friendly : f.Gdi;
            var bounds = $"{f.Area.L},{f.Area.T},{f.Area.R - f.Area.L}x{f.Area.B - f.Area.T}";
            var id = used.Contains(name) ? bounds : name;
            for (var n = 2; used.Contains(id); n++) id = $"{bounds}#{n}";
            used.Add(id);
            list.Add(new(id, new(f.Area.L, f.Area.T, f.Area.R - f.Area.L, f.Area.B - f.Area.T), f.Scale, f.Main));
        }
        // Nothing changed: the same list, so nobody works for nothing.
        return list.SequenceEqual(_displays) ? _displays : list;
    }
}

/// <summary>Keys, text, mouse: one thread, in the order they came, always on the desktop that has the keyboard.</summary>
[SupportedOSPlatform("windows")]
sealed unsafe class Hands
{
    readonly Look _look;
    readonly Action<string> _log;
    readonly LinkedList<GuardOrder> _waiting = new();
    readonly InputDesktop _desktop = new();
    readonly HashSet<int> _keys = [];
    readonly HashSet<RoamButton> _buttons = [];
    readonly Thread _thread;
    double _wheelX, _wheelY;
    long _followed, _toldFailure;
    bool _awake;

    public Hands(Look look, Action<string> log)
    {
        (_look, _log) = (look, log);
        _thread = new Thread(Work) { IsBackground = true, Name = "Guard hands", Priority = ThreadPriority.Highest };
        _thread.Start();
    }

    public void Do(GuardOrder order)
    {
        lock (_waiting)
        {
            // Only the newest place counts; what was asked relatively adds up.
            if (order.Kind == GuardOrderKind.Move && _waiting.Last?.Value.Kind == GuardOrderKind.Move) _waiting.Last.Value = order;
            else if (order.Kind == GuardOrderKind.Rel && _waiting.Last?.Value is { Kind: GuardOrderKind.Rel } r) _waiting.Last.Value = new() { Kind = GuardOrderKind.Rel, X = r.X + order.X, Y = r.Y + order.Y };
            else _waiting.AddLast(order);
            Monitor.Pulse(_waiting);
        }
    }

    /// <summary>The service is gone: let go of everything, then end.</summary>
    public void End()
    {
        lock (_waiting) { foreach (var o in _waiting) o.Wipe(); _waiting.Clear(); }
        using var done = new ManualResetEventSlim();
        _last = done;
        Do(new() { Kind = GuardOrderKind.LetGo });
        done.Wait(1000);
    }
    volatile ManualResetEventSlim? _last;

    void Work()
    {
        while (true)
        {
            GuardOrder order;
            lock (_waiting)
            {
                while (_waiting.Count == 0) Monitor.Wait(_waiting);
                order = _waiting.First!.Value;
                _waiting.RemoveFirst();
            }
            try { Carry(order); }
            finally { order.Wipe(); }
            if (order.Kind == GuardOrderKind.LetGo) _last?.Set();
        }
    }

    void Carry(GuardOrder o)
    {
        // A desktop can change between any two keys; while the mouse only moves, a few looks a second do.
        var now = Environment.TickCount64;
        if (o.Kind is not (GuardOrderKind.Move or GuardOrderKind.Rel) || now - _followed > 40) { _desktop.Follow(); _followed = now; }
        switch (o.Kind)
        {
            case GuardOrderKind.Move: MoveTo(o.X, o.Y); break;
            case GuardOrderKind.Rel: Mouse(0x1, (int)Math.Round(o.X), (int)Math.Round(o.Y), 0); break;
            case GuardOrderKind.Button: Button((RoamButton)o.Code, o.On); break;
            case GuardOrderKind.Wheel:
                (_wheelX, _wheelY) = (_wheelX + o.X, _wheelY + o.Y);
                var (h, v) = ((int)_wheelX, (int)_wheelY);
                (_wheelX, _wheelY) = (_wheelX - h, _wheelY - v);
                if (v != 0) Mouse(0x0800, 0, 0, unchecked((uint)v));
                if (h != 0) Mouse(0x1000, 0, 0, unchecked((uint)h));
                break;
            case GuardOrderKind.Key: Key((int)o.Code, o.On); break;
            case GuardOrderKind.Text: Type(o.Text); break;
            case GuardOrderKind.WakeScreen: Wake(); break;
            case GuardOrderKind.Password: Open(o.Text); break;
            case GuardOrderKind.LetGo: LetGo(); break;
        }
    }

    void MoveTo(double x, double y)
    {
        var (px, py) = RoamGeometry.DipToPixel(x, y, _look.Displays);
        var (left, top, w, h) = (GuardNative.GetSystemMetrics(76), GuardNative.GetSystemMetrics(77), GuardNative.GetSystemMetrics(78), GuardNative.GetSystemMetrics(79));
        Mouse(0x1 | 0x8000 | 0x4000, (int)Math.Round((px - left) * 65535.0 / Math.Max(1, w - 1)), (int)Math.Round((py - top) * 65535.0 / Math.Max(1, h - 1)), 0);
    }

    void Button(RoamButton b, bool down)
    {
        if (down) _buttons.Add(b); else if (!_buttons.Remove(b)) return;
        // Windows swaps the two for a left-handed mouse; swapped here once more, the device's own buttons stay what they are.
        if (GuardNative.GetSystemMetrics(23) != 0) b = b switch { RoamButton.Left => RoamButton.Right, RoamButton.Right => RoamButton.Left, _ => b };
        var (flags, data) = b switch
        {
            RoamButton.Left => (down ? 0x2u : 0x4u, 0u), RoamButton.Right => (down ? 0x8u : 0x10u, 0u), RoamButton.Middle => (down ? 0x20u : 0x40u, 0u),
            RoamButton.Back => (down ? 0x80u : 0x100u, 1u), _ => (down ? 0x80u : 0x100u, 2u),
        };
        Mouse(flags, 0, 0, data);
    }

    void Key(int usage, bool down)
    {
        if (RoamKeys.ToWindows(usage) is not { } k) return;
        if (down) _keys.Add(usage); else if (!_keys.Remove(usage)) return;
        var flags = (down ? 0u : 2u) | (k.Extended ? 1u : 0u);
        Press(k.ByVk ? k.Vk : (ushort)0, k.Scan, k.ByVk ? flags : flags | 8);
    }

    void Type(char[] text)
    {
        foreach (var c in text)
        {
            // A long text can outlast the desktop it began on; what is left mustn't land on another one.
            var before = _desktop.Name;
            _desktop.Follow();
            if (_desktop.Name != before) return;
            var usage = c switch { '\n' => 0x28, '\r' => 0, '\t' => 0x2B, '\b' => 0x2A, _ => -1 };
            if (usage > 0) { Key(usage, true); Key(usage, false); }
            else if (usage < 0) { Press(0, c, 4); Press(0, c, 4 | 2); }
            Thread.Sleep(4); // the sign-in page drops keys that come all at once
        }
    }

    /// <summary>Display on and the curtain up: a small move of the mouse and a tap of a key that writes nothing.</summary>
    void Wake()
    {
        GuardNative.SetThreadExecutionState(0x2 /* display, now */);
        Mouse(0x1, 1, 0, 0);
        Mouse(0x1, -1, 0, 0);
        if (_look.State.Desk is not (GuardState.AtLock or GuardState.AtSignIn)) return;
        Press(0x11 /* Ctrl */, 0x1D, 0);
        Press(0x11, 0x1D, 2);
    }

    /// <summary>§23.5: the curtain up, whatever stood in the box out, the password in, Enter. Only at the lock or sign-in screen, never anywhere else.</summary>
    void Open(char[] password)
    {
        bool There() => _desktop.Follow() && _desktop.Name == "Winlogon" && _look.State.Desk is GuardState.AtLock or GuardState.AtSignIn;
        if (!There()) return;
        Wake();
        Thread.Sleep(1500); // the curtain takes a moment, and the keyboard goes to the box when it's up
        if (!There()) return;
        Press(0x11, 0x1D, 0); Press(0x41, 0x1E, 0); Press(0x41, 0x1E, 2); Press(0x11, 0x1D, 2); // Ctrl+A
        Press(0x2E, 0x53, 1); Press(0x2E, 0x53, 1 | 2); // Delete
        foreach (var c in password)
        {
            if (!There()) return;
            Press(0, c, 4); Press(0, c, 4 | 2);
            Thread.Sleep(8);
        }
        Key(0x28, true); Key(0x28, false);
    }

    void LetGo()
    {
        foreach (var k in _keys.ToList()) Key(k, false);
        foreach (var b in _buttons.ToList()) Button(b, false);
        if (_awake) GuardNative.SetThreadExecutionState(0x80000000);
        _awake = false;
    }

    void Mouse(uint flags, int x, int y, uint data)
    {
        var i = new GuardNative.Input { Type = 0 };
        i.U.Mouse = new() { X = x, Y = y, Data = data, Flags = flags, Extra = Roam.Windows.WindowsRoamPlatform.Marker };
        Send(i);
    }

    void Press(ushort vk, ushort scan, uint flags)
    {
        var i = new GuardNative.Input { Type = 1 };
        i.U.Key = new() { Vk = vk, Scan = scan, Flags = flags, Extra = Roam.Windows.WindowsRoamPlatform.Marker };
        Send(i);
    }

    void Send(GuardNative.Input i)
    {
        // The monitor stays on while someone drives.
        if (!_awake) _awake = GuardNative.SetThreadExecutionState(0x80000003) != 0;
        if (GuardNative.SendInput(1, &i, sizeof(GuardNative.Input)) != 0) return;
        var error = Marshal.GetLastPInvokeError();
        // Perhaps the desktop moved on in between: there, and once more.
        if (_desktop.Follow() && GuardNative.SendInput(1, &i, sizeof(GuardNative.Input)) != 0) return;
        if (Environment.TickCount64 - _toldFailure < 5000) return;
        _toldFailure = Environment.TickCount64;
        _log($"Windows took no input on {_desktop.Name} (error {error})");
    }
}

/// <summary>Pictures of the desktop with the keyboard while it isn't the person's own: at most 8 a second, and only when something changed.</summary>
[SupportedOSPlatform("windows")]
sealed unsafe class Eyes
{
    const int Quality = 70, EveryMs = 125;
    readonly Look _look;
    readonly Action<byte[]> _tell;
    readonly Action<string> _log;
    readonly AutoResetEvent _wake = new(false);
    readonly InputDesktop _desktop = new();
    volatile GuardOrder? _want;
    byte[] _last = [], _jpeg = [];
    uint _seq;

    public Eyes(Look look, Action<byte[]> tell, Action<string> log)
    {
        (_look, _tell, _log) = (look, tell, log);
        new Thread(Watch) { IsBackground = true, Name = "Guard eyes" }.Start();
    }

    /// <summary>Asked again, it shows the whole picture again, changed or not.</summary>
    public void Want(GuardOrder? order) { _want = order; _again = true; _wake.Set(); }
    volatile bool _again;

    void Watch()
    {
        (float, float) cursor = default;
        long told = 0;
        while (true)
        {
            if (_want is not { } want) { _last = _jpeg = []; _wake.WaitOne(); continue; }
            var begun = Environment.TickCount64;
            try
            {
                if (_look.State.CanBeSeen && _desktop.Follow() && _desktop.Name != "Default")
                {
                    var id = new string(want.Text);
                    var display = _look.Displays.FirstOrDefault(d => d.Id == id) ?? _look.Displays.FirstOrDefault(d => d.Primary) ?? _look.Displays.FirstOrDefault();
                    if (display is not null)
                    {
                        var w = Math.Min((int)want.Code, (int)display.Pixels.W);
                        var h = Math.Max(1, (int)Math.Round(w * display.Pixels.H / display.Pixels.W));
                        var pixels = Take(display.Pixels, w, h);
                        var at = GuardNative.GetCursorPos(out var p) ? ((float)((p.X - display.Pixels.X) / display.Pixels.W), (float)((p.Y - display.Pixels.Y) / display.Pixels.H)) : cursor;
                        if (pixels is not null)
                        {
                            var changed = !pixels.AsSpan().SequenceEqual(_last);
                            if (changed) { _last = pixels; _jpeg = JpegFrameEncoder.Encode(pixels, w, h, w * 4, Quality); }
                            if (changed || at != cursor || _again)
                            {
                                (_again, cursor) = (false, at);
                                _tell(GuardPicture.Make(++_seq, w, h, at.Item1, at.Item2, _jpeg));
                            }
                        }
                    }
                }
                else (_last, _again) = ([], true);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (Environment.TickCount64 - told > 10_000) { told = Environment.TickCount64; _log($"no picture: {e.GetType().Name}"); }
            }
            _wake.WaitOne((int)Math.Max(20, EveryMs - (Environment.TickCount64 - begun)));
        }
    }

    /// <summary>One monitor, made smaller by Windows, as BGRA rows from the top.</summary>
    static byte[]? Take(RoamRect from, int w, int h)
    {
        var screen = GuardNative.GetDC(0);
        if (screen == 0) return null;
        nint memory = 0, bitmap = 0, old = 0;
        try
        {
            memory = GuardNative.CreateCompatibleDC(screen);
            var head = new GuardNative.BitmapHead { Size = 40, W = w, H = -h, Planes = 1, Bits = 32 };
            void* bits;
            bitmap = GuardNative.CreateDIBSection(screen, &head, 0, &bits, 0, 0);
            if (bitmap == 0) return null;
            old = GuardNative.SelectObject(memory, bitmap);
            GuardNative.SetStretchBltMode(memory, 4 /* HALFTONE */);
            if (!GuardNative.StretchBlt(memory, 0, 0, w, h, screen, (int)from.X, (int)from.Y, (int)from.W, (int)from.H, 0x00CC0020 /* SRCCOPY */)) return null;
            GuardNative.GdiFlush();
            return new ReadOnlySpan<byte>(bits, w * h * 4).ToArray();
        }
        finally
        {
            if (old != 0) GuardNative.SelectObject(memory, old);
            if (bitmap != 0) GuardNative.DeleteObject(bitmap);
            if (memory != 0) GuardNative.DeleteDC(memory);
            GuardNative.ReleaseDC(0, screen);
        }
    }
}

/// <summary>
/// "● Phone is controlling this PC · Stop" at the top of the main monitor, on the person's own desktop. Drawn by the guard itself, so it's
/// there whether H.I.B runs or not, and no normal program can press, move or close it (Windows shields the system's windows from them).
/// </summary>
[SupportedOSPlatform("windows")]
sealed unsafe class Pill(Look look, Action stop)
{
    static Pill? s_one;
    static bool s_known;
    const uint Close = 0x8001;
    readonly object _gate = new();
    nint _window;
    string _text = "";
    int _stopFrom;
    double _scale = 1;

    public void Show(string? device)
    {
        lock (_gate)
        {
            if (_window != 0) { GuardNative.PostMessageW(_window, Close, 0, 0); _window = 0; }
            if (device is null) return;
            _text = $"{device} is controlling this PC";
            using var ready = new ManualResetEventSlim();
            var t = new Thread(() => Live(ready)) { IsBackground = true, Name = "Guard pill" };
            t.Start();
            ready.Wait(2000);
        }
    }

    void Live(ManualResetEventSlim ready)
    {
        // Its own desktop for good: the person's. While another one has the keyboard nobody needs it.
        var desktop = GuardNative.OpenDesktopW("Default", 0, false, 0x10000000);
        if (desktop == 0 || !GuardNative.SetThreadDesktop(desktop)) { ready.Set(); return; }
        nint window = 0;
        fixed (char* name = "HIB.GuardPill")
        {
            s_one = this;
            var module = GuardNative.GetModuleHandleW(null);
            if (!s_known)
            {
                var c = new GuardNative.WindowClass { Size = (uint)sizeof(GuardNative.WindowClass), Proc = &Proc, Instance = module, Cursor = GuardNative.LoadCursorW(0, 32512), Name = name };
                s_known = GuardNative.RegisterClassExW(&c) != 0;
            }
            var main = look.Displays.FirstOrDefault(d => d.Primary) ?? look.Displays.FirstOrDefault();
            _scale = main?.SafeScale ?? 1;
            var (w, h) = (S(40 + _text.Length * 7.4 + 84), S(38));
            _stopFrom = w - S(72);
            var (x, y) = main is null ? (0, 0) : ((int)(main.Pixels.X + (main.Pixels.W - w) / 2), (int)main.Pixels.Y + S(12));
            fixed (char* title = "H.I.B Guard")
                window = GuardNative.CreateWindowExW(0x8 | 0x80 | 0x08000000 /* on top, no taskbar, never takes the keyboard */, name, title, 0x80000000, x, y, w, h, 0, 0, module, 0);
            if (window != 0)
            {
                GuardNative.SetWindowRgn(window, GuardNative.CreateRoundRectRgn(0, 0, w + 1, h + 1, h, h), false);
                GuardNative.ShowWindow(window, 4 /* without taking the keyboard */);
            }
        }
        _window = window;
        ready.Set();
        if (window == 0) return;
        while (GuardNative.GetMessageW(out var m, 0, 0, 0) > 0) GuardNative.DispatchMessageW(in m);
    }

    int S(double v) => (int)Math.Round(v * _scale);

    [UnmanagedCallersOnly]
    static nint Proc(nint window, uint message, nint w, nint l)
    {
        var self = s_one;
        switch (message)
        {
            case Close: GuardNative.DestroyWindow(window); return 0;
            case 0x0002 /* DESTROY */: GuardNative.PostQuitMessage(0); return 0;
            case 0x0021 /* MOUSEACTIVATE */: return 3;
            case 0x0202 /* LBUTTONUP */: if (self is not null && (short)(l & 0xFFFF) >= self._stopFrom) ThreadPool.QueueUserWorkItem(_ => self.PressStop()); return 0;
            case 0x000F /* PAINT */: if (self is not null) { self.Draw(window); return 0; } break;
        }
        return GuardNative.DefWindowProcW(window, message, w, l);
    }

    void PressStop() => stop();

    static uint Rgb(int r, int g, int b) => (uint)(r | g << 8 | b << 16);

    void Draw(nint window)
    {
        GuardNative.Paint paint;
        var dc = GuardNative.BeginPaint(window, &paint);
        try
        {
            var (w, h) = (_stopFrom + S(72), S(38));
            nint ink = GuardNative.CreateSolidBrush(Rgb(0x09, 0x0C, 0x21)), edge = GuardNative.CreatePen(0, Math.Max(1, S(1)), Rgb(0x7F, 0xAC, 0x31)), lime = GuardNative.CreateSolidBrush(Rgb(0xBA, 0xFF, 0x38)),
                red = GuardNative.CreateSolidBrush(Rgb(0xFF, 0x5A, 0x5F)), none = GuardNative.CreatePen(5, 0, 0), font = GuardNative.CreateFontW(-S(13), 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
            nint b = GuardNative.SelectObject(dc, ink), p = GuardNative.SelectObject(dc, edge), f = GuardNative.SelectObject(dc, font);
            GuardNative.RoundRect(dc, 0, 0, w, h, h, h);
            GuardNative.SelectObject(dc, none);
            GuardNative.SelectObject(dc, lime);
            GuardNative.Ellipse(dc, S(16), h / 2 - S(4), S(25), h / 2 + S(5));
            GuardNative.SelectObject(dc, red);
            GuardNative.RoundRect(dc, _stopFrom + S(4), S(6), w - S(7), h - S(5), h, h);
            GuardNative.SetBkMode(dc, 1);
            GuardNative.SetTextColor(dc, Rgb(255, 255, 255));
            var words = new GuardNative.Rect { L = S(34), T = 0, R = _stopFrom - S(6), B = h };
            GuardNative.DrawTextW(dc, _text, -1, &words, 0x4 | 0x20 | 0x8000 | 0x800 /* middle, one line, … at the end, & as it is */);
            var button = new GuardNative.Rect { L = _stopFrom + S(4), T = 0, R = w - S(7), B = h };
            GuardNative.DrawTextW(dc, "Stop", -1, &button, 0x1 | 0x4 | 0x20);
            GuardNative.SelectObject(dc, b); GuardNative.SelectObject(dc, p); GuardNative.SelectObject(dc, f);
            foreach (var thing in new[] { ink, edge, lime, red, none, font }) GuardNative.DeleteObject(thing);
        }
        finally { GuardNative.EndPaint(window, &paint); }
    }
}
