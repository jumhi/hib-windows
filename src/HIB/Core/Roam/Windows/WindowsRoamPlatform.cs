// H.I.B Roam on Windows (docs/SPACE.md §9.1): the mechanism Deskflow uses on its Windows server and client,
// written for H.I.B. A dedicated thread with its own message loop owns WH_MOUSE_LL / WH_KEYBOARD_LL hooks and
// a 1×1 "hider" window. Hook callbacks only decide swallow-or-pass and queue an event; the engine runs
// elsewhere. While capturing, physical mouse moves are swallowed (so the cursor never budges from where it
// is parked, hidden under the hider) and the hook's would-be position minus the park point is the relative
// motion. Injection is SendInput with scancodes (E0 → KEYEVENTF_EXTENDEDKEY) and our dwExtraInfo marker, so
// our own events are never mistaken for the user's. No admin needed; Windows doesn't let a normal process
// drive elevated windows or the secure desktop (lock screen, UAC) — the engine's UIPI guard says so (SPACE.md §12.2).
// Round 2 (§12.2–§12.5): the hook also reads the Roam hotkeys (Scroll Lock, Ctrl+Alt+Shift+L / arrows) in Watch and
// Capture and eats the key that fires one; keys with no HID usage are reported (counted, never sent); relative motion
// (ctlRel) is injected without MOUSEEVENTF_ABSOLUTE; SendInput returning 0 is logged with GetLastError (rate-limited).
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace HIB.Core.Roam.Windows;

[SupportedOSPlatform("windows")]
public sealed unsafe partial class WindowsRoamPlatform : IRoamPlatform
{
    /// <summary>Our dwExtraInfo on every injected event ("HIBR").</summary>
    public const uint Marker = 0x48494252;


    static WindowsRoamPlatform? s_current;

    readonly Channel<RoamInput> _events = Channel.CreateUnbounded<RoamInput>(new UnboundedChannelOptions { SingleReader = true });
    readonly Thread _thread;
    readonly ManualResetEventSlim _ready = new();
    uint _threadId;
    nint _mouseHook, _keyHook, _hider;
    volatile int _mode;
    bool _disposed;

    // Hook-thread state (only touched on _thread).
    int _curX, _curY;
    bool _hidden;
    bool _captureInit;
    readonly RoamPhysicalMotion _physMotion = new();
    bool _hiddenInPlace;
    readonly bool[] _buttons = new bool[5];
    readonly bool[] _buttonsBefore = new bool[5];
    readonly HashSet<uint> _keysDown = new();
    readonly HashSet<uint> _keepLocal = new();
    readonly RoamHotkeyDetector _hotkeys = new();

    // SendInput failures (any injecting thread): counted, logged at most every 5 s.
    long _failures;
    long _lastFailureLog;

    // Injection: the virtual desktop in pixels (set by the engine from Avalonia's screens; read on the input thread,
    // so it is swapped as a whole).
    RoamRect[] _desktop = { default };

    public WindowsRoamPlatform()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        s_current = this;
        _thread = new Thread(Run) { IsBackground = true, Name = "H.I.B Roam input" };
        _thread.Start();
        if (!_ready.Wait(TimeSpan.FromSeconds(5))) throw new InvalidOperationException("Roam input thread didn't start");
        _ = Task.Run(() => RoamInputPump.RunAsync(_events.Reader, Raise));
    }

    public bool IsAvailable => _threadId != 0 && !_disposed;
    public string UnavailableReason => "Mouse & keyboard sharing couldn't start on this PC";
    public string Platform => "windows";
    public RoamInputMode Mode => (RoamInputMode)_mode;
    public event Action<RoamInput>? Input;
    public Action<string>? Log { get; set; }

    /// <summary>The virtual desktop in pixels (the monitors' union), for absolute SendInput moves.</summary>
    public void SetDisplays(IReadOnlyList<RoamDisplay> displays)
        => Volatile.Write(ref _desktop, new[] { RoamGeometry.Bounds(System.Linq.Enumerable.Select(displays, d => d.Pixels)) });

    public void SetMode(RoamInputMode mode)
    {
        _mode = (int)mode;
        Post(CmdHooks, mode == RoamInputMode.Off ? 0 : 1, 0);
    }

    public void Park(double px, double py, bool hide) => Post(hide ? CmdParkHidden : CmdParkVisible, (int)Math.Round(px), (int)Math.Round(py));

    public void Unpark(double px, double py) => Post(CmdUnpark, (int)Math.Round(px), (int)Math.Round(py));

    public void HideUntilMoved() => Post(CmdHideInPlace, 0, 0);

    // ---------------- the input thread ----------------

    const uint WM_APP = 0x8000;
    const uint CmdHooks = WM_APP + 1, CmdParkHidden = WM_APP + 2, CmdParkVisible = WM_APP + 3, CmdUnpark = WM_APP + 4,
        CmdHideInPlace = WM_APP + 5;
    const uint WM_QUIT = 0x0012, WM_SETCURSOR = 0x0020;

    void Post(uint cmd, int a, int b)
    {
        if (_threadId != 0) PostThreadMessageW(_threadId, cmd, a, b);
    }

    void Run()
    {
        try { SetThreadDpiAwarenessContext(-4); } catch { } // per-monitor v2: hook points and SetCursorPos in physical pixels
        _threadId = GetCurrentThreadId();
        PeekMessageW(out _, 0, 0, 0, 0); // create the message queue
        try { _hider = CreateHider(); } catch { _hider = 0; }
        _ready.Set();
        while (GetMessageW(out var msg, 0, 0, 0) > 0)
        {
            if (msg.hwnd == 0 && msg.message is >= CmdHooks and <= CmdHideInPlace)
            {
                try { Command(msg.message, (int)msg.wParam, (int)msg.lParam); } catch { }
                continue;
            }
            TranslateMessage(in msg);
            DispatchMessageW(in msg);
        }
        Unhook();
        if (_hidden) ShowCursorUntil(true);
        if (_hider != 0) DestroyWindow(_hider);
    }

    void Command(uint cmd, int a, int b)
    {
        switch (cmd)
        {
            case CmdHooks:
                if (a != 0) Hook();
                else Unhook();
                break;
            case CmdParkHidden:
            case CmdParkVisible:
                _hiddenInPlace = false;
                _curX = a;
                _curY = b;
                if (cmd == CmdParkHidden && _hider != 0)
                {
                    // Deskflow's hider: a tiny topmost window of ours under the parked cursor, whose cursor is none.
                    SetWindowPos(_hider, -1 /* HWND_TOPMOST */, a, b, 1, 1, 0x0010 /* NOACTIVATE */ | 0x0040 /* SHOWWINDOW */);
                    SetCursorPos(a, b);
                    SetCursor(0);
                    if (!_hidden) ShowCursorUntil(false);
                    _hidden = true;
                }
                else SetCursorPos(a, b);
                break;
            case CmdUnpark:
                _hiddenInPlace = false;
                if (_hidden)
                {
                    if (_hider != 0) ShowWindow(_hider, 0 /* SW_HIDE */);
                    ShowCursorUntil(true);
                    _hidden = false;
                }
                SetCursorPos(a, b);
                _curX = a;
                _curY = b;
                break;
            case CmdHideInPlace:
                // §12.7: the hider slides under the cursor where it is; the cursor shows again the moment this PC's own
                // mouse moves it off that one pixel (and the hook tidies up below).
                if (_hider == 0 || _hidden || (RoamInputMode)_mode == RoamInputMode.Capture || !GetCursorPos(out var at)) break;
                SetWindowPos(_hider, -1 /* HWND_TOPMOST */, at.X, at.Y, 1, 1, 0x0010 /* NOACTIVATE */ | 0x0040 /* SHOWWINDOW */);
                SetCursor(0);
                ShowCursorUntil(false);
                _hiddenInPlace = true;
                break;
        }
    }

    /// <summary>On the hook thread: this PC's own mouse moved — the hidden-in-place cursor shows again.</summary>
    void RevealIfHidden()
    {
        if (!_hiddenInPlace) return;
        _hiddenInPlace = false;
        if (_hider != 0) ShowWindow(_hider, 0 /* SW_HIDE */);
        ShowCursorUntil(true);
    }

    /// <summary>ShowCursor keeps a counter: call it until it is where we want it (Deskflow's setCursorVisibility).</summary>
    static void ShowCursorUntil(bool visible)
    {
        for (var i = 0; i < 10; i++)
        {
            var count = ShowCursor(visible ? 1 : 0);
            if (visible ? count >= 0 : count < 0) return;
        }
    }

    void Hook()
    {
        var module = GetModuleHandleW(null);
        if (_mouseHook == 0) _mouseHook = SetWindowsHookExW(14 /* WH_MOUSE_LL */, &MouseProc, module, 0);
        if (_keyHook == 0) _keyHook = SetWindowsHookExW(13 /* WH_KEYBOARD_LL */, &KeyboardProc, module, 0);
        if (GetCursorPos(out var p))
        {
            _curX = p.X;
            _curY = p.Y;
        }
    }

    void Unhook()
    {
        if (_mouseHook != 0) UnhookWindowsHookEx(_mouseHook);
        if (_keyHook != 0) UnhookWindowsHookEx(_keyHook);
        _mouseHook = _keyHook = 0;
        _keysDown.Clear();
        _hotkeys.Reset();
        Array.Clear(_buttons);
    }

    nint CreateHider()
    {
        fixed (char* name = "HIB.RoamHider")
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &HiderProc,
                hInstance = GetModuleHandleW(null),
                hCursor = 0, // no cursor over it
                lpszClassName = name,
            };
            RegisterClassExW(&wc);
            // Topmost tool window that never activates; not WS_EX_TRANSPARENT, so it owns the cursor above it.
            return CreateWindowExW(0x00000008 /* TOPMOST */ | 0x00000080 /* TOOLWINDOW */ | 0x08000000 /* NOACTIVATE */,
                name, name, 0x80000000 /* WS_POPUP */, 0, 0, 1, 1, 0, 0, wc.hInstance, 0);
        }
    }

    [UnmanagedCallersOnly]
    static nint HiderProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WM_SETCURSOR)
        {
            SetCursor(0);
            return 1;
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    // ---------------- hooks (fast: decide, queue, return) ----------------

    const nint WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202, WM_RBUTTONDOWN = 0x0204, WM_RBUTTONUP = 0x0205,
        WM_MBUTTONDOWN = 0x0207, WM_MBUTTONUP = 0x0208, WM_MOUSEWHEEL = 0x020A, WM_XBUTTONDOWN = 0x020B, WM_XBUTTONUP = 0x020C, WM_MOUSEHWHEEL = 0x020E;
    const nint WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104;

    [UnmanagedCallersOnly]
    static nint MouseProc(int code, nint wParam, nint lParam)
    {
        var self = s_current;
        if (code >= 0 && self is not null)
        {
            try
            {
                if (self.OnMouse(wParam, (MSLLHOOKSTRUCT*)lParam)) return 1;
            }
            catch { /* never let an exception cross the hook */ }
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    [UnmanagedCallersOnly]
    static nint KeyboardProc(int code, nint wParam, nint lParam)
    {
        var self = s_current;
        if (code >= 0 && self is not null)
        {
            try
            {
                if (self.OnKey(wParam, (KBDLLHOOKSTRUCT*)lParam)) return 1;
            }
            catch { }
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    void Emit(RoamInput e) => _events.Writer.TryWrite(e);

    bool AnyButton => _buttons[0] || _buttons[1] || _buttons[2] || _buttons[3] || _buttons[4];

    void EnterCaptureIfNeeded(RoamInputMode mode)
    {
        if (mode != RoamInputMode.Capture)
        {
            _captureInit = false;
            return;
        }
        if (_captureInit) return;
        _captureInit = true;
        // Keys and buttons already down when we crossed stay this computer's (their releases pass through here).
        _keepLocal.Clear();
        foreach (var k in _keysDown) _keepLocal.Add(k);
        Array.Copy(_buttons, _buttonsBefore, _buttons.Length);
    }

    bool OnMouse(nint msg, MSLLHOOKSTRUCT* info)
    {
        // Anything injected (ours or another program's) is never captured nor taken as the user's hand.
        if ((info->flags & 0x3) != 0 || info->dwExtraInfo == Marker)
        {
            // Driven again: the cursor moves under the other computer's hand, so it shows.
            if (msg == WM_MOUSEMOVE && (RoamInputMode)_mode == RoamInputMode.Controlled) RevealIfHidden();
            return false;
        }
        var mode = (RoamInputMode)_mode;
        EnterCaptureIfNeeded(mode);
        int x = info->pt.X, y = info->pt.Y;
        if (mode != RoamInputMode.Capture) RevealIfHidden();

        if (msg == WM_MOUSEMOVE)
        {
            switch (mode)
            {
                case RoamInputMode.Capture:
                {
                    // Swallowed, so the cursor stays parked: the would-be position minus the park point is the motion.
                    var dx = x - _curX;
                    var dy = y - _curY;
                    if (dx != 0 || dy != 0) Emit(RoamInput.Motion(dx, dy));
                    return true;
                }
                case RoamInputMode.Watch:
                    Emit(RoamInput.Pointer(x, y, AnyButton));
                    _curX = x;
                    _curY = y;
                    return false;
                case RoamInputMode.Controlled:
                {
                    // §12.7: measured from where the cursor really is now (the other computer's injected moves put it
                    // there — not from the last place this mouse left it), and only quick motion adds up.
                    int fromX = _curX, fromY = _curY;
                    if (GetCursorPos(out var now))
                    {
                        fromX = now.X;
                        fromY = now.Y;
                    }
                    _curX = x;
                    _curY = y;
                    if (_physMotion.Feed(x - fromX, y - fromY, Environment.TickCount64)) Emit(RoamInput.Physical());
                    return false;
                }
                default:
                    return false;
            }
        }

        if (msg == WM_MOUSEWHEEL || msg == WM_MOUSEHWHEEL)
        {
            if (mode == RoamInputMode.Capture)
            {
                var (dx, dy) = RoamWheel.FromWindows(RoamWheel.HighWord(info->mouseData), msg == WM_MOUSEHWHEEL);
                Emit(RoamInput.Scroll(dx, dy));
                return true;
            }
            if (mode == RoamInputMode.Controlled) Emit(RoamInput.Physical());
            return false;
        }

        RoamButton b;
        bool down;
        switch (msg)
        {
            case WM_LBUTTONDOWN: b = RoamButton.Left; down = true; break;
            case WM_LBUTTONUP: b = RoamButton.Left; down = false; break;
            case WM_RBUTTONDOWN: b = RoamButton.Right; down = true; break;
            case WM_RBUTTONUP: b = RoamButton.Right; down = false; break;
            case WM_MBUTTONDOWN: b = RoamButton.Middle; down = true; break;
            case WM_MBUTTONUP: b = RoamButton.Middle; down = false; break;
            case WM_XBUTTONDOWN:
            case WM_XBUTTONUP:
                b = (info->mouseData >> 16) == 2 ? RoamButton.Forward : RoamButton.Back;
                down = msg == WM_XBUTTONDOWN;
                break;
            default:
                return false;
        }
        var i = (int)b;
        _buttons[i] = down;
        switch (mode)
        {
            case RoamInputMode.Capture:
                if (!down && _buttonsBefore[i])
                {
                    // Held since before we crossed (a file drag): its release belongs here — it ends the parked drag
                    // on the drop catcher — and the engine learns the drop happened.
                    _buttonsBefore[i] = false;
                    Emit(RoamInput.Press(b, false));
                    return false;
                }
                Emit(RoamInput.Press(b, down));
                return true;
            case RoamInputMode.Watch:
                Emit(RoamInput.Press(b, down));
                return false;
            case RoamInputMode.Controlled:
                Emit(RoamInput.Physical());
                return false;
            default:
                return false;
        }
    }

    bool OnKey(nint msg, KBDLLHOOKSTRUCT* info)
    {
        if ((info->flags & 0x12) != 0 || info->dwExtraInfo == Marker) return false; // LLKHF_INJECTED | LLKHF_LOWER_IL_INJECTED
        var mode = (RoamInputMode)_mode;
        EnterCaptureIfNeeded(mode);
        var down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
        var vk = info->vkCode;
        int? usage = null;
        var scan = (int)info->scanCode;
        var extended = (info->flags & 0x1) != 0;
        if (mode is RoamInputMode.Capture or RoamInputMode.Watch)
        {
            if (scan == 0) scan = (int)MapVirtualKeyW(vk, 4 /* MAPVK_VK_TO_VSC_EX */);
            extended |= (scan & 0xE000) == 0xE000;
            usage = RoamKeys.FromWindows(scan & 0x2FF, extended, (int)vk);
            // §12.5 hotkeys on this computer's own keyboard: the key that fires one never reaches an app or the other computer.
            if (usage is { } hu && !_keepLocal.Contains(vk))
            {
                var hot = _hotkeys.Feed(hu, down);
                if (hot.Fire != RoamHotkey.None)
                {
                    // §12.8: a shortcut with Win or Alt — the eaten key would leave a lone Win/Alt release that opens
                    // Start or the menu bar; an unassigned key tap (ours, marked) tells Windows a key was used.
                    if ((_hotkeys.Held & (RoamMods.Win | RoamMods.Alt)) != 0) MaskModifierRelease();
                    Emit(RoamInput.Hot(hot.Fire));
                }
                if (hot.Swallow) return true;
            }
        }
        if (mode == RoamInputMode.Capture)
        {
            if (_keepLocal.Contains(vk))
            {
                // Down before we crossed: repeats are dropped, the release passes so this computer's state is right.
                if (down) return true;
                _keepLocal.Remove(vk);
                _keysDown.Remove(vk);
                return false;
            }
            if (down) _keysDown.Add(vk);
            else _keysDown.Remove(vk);
            if (usage is { } u) Emit(RoamInput.KeyEvent(u, down));
            else if (down && (scan & 0x200) == 0) Emit(RoamInput.Unmapped((int)vk, scan & 0xFF, extended)); // §12.2: counted, never sent
            return true;
        }
        if (down) _keysDown.Add(vk);
        else _keysDown.Remove(vk);
        // §9.1 someone typed here while driven; §18.4 someone typed here while every screen of this PC is dark.
        if (mode == RoamInputMode.Controlled || (mode == RoamInputMode.Watch && down)) Emit(RoamInput.Physical());
        return false;
    }

    void Raise(RoamInput e)
    {
        try { Input?.Invoke(e); } catch { }
    }

    // ---------------- injection (any thread) ----------------

    public void InjectMove(double px, double py)
    {
        var d = Volatile.Read(ref _desktop)[0];
        if (d.IsEmpty)
        {
            d = new RoamRect(GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));
            if (d.IsEmpty) return;
        }
        var nx = (int)Math.Round((px - d.X) * 65535.0 / Math.Max(1, d.W - 1));
        var ny = (int)Math.Round((py - d.Y) * 65535.0 / Math.Max(1, d.H - 1));
        SendMouse(0x0001 /* MOVE */ | 0x8000 /* ABSOLUTE */ | 0x4000 /* VIRTUALDESK */, nx, ny, 0);
    }

    public void InjectRelative(int dx, int dy)
    {
        // §12.4: no MOUSEEVENTF_ABSOLUTE, so a game reading raw input sees the motion itself.
        if (dx != 0 || dy != 0) SendMouse(0x0001 /* MOVE */, dx, dy, 0);
    }

    public void InjectButton(RoamButton button, bool down)
    {
        // Windows swaps left/right for a left-handed mouse; pre-swap so the controller's handedness wins (as Deskflow does).
        if (GetSystemMetrics(23 /* SM_SWAPBUTTON */) != 0)
            button = button switch { RoamButton.Left => RoamButton.Right, RoamButton.Right => RoamButton.Left, _ => button };
        var (flags, data) = button switch
        {
            RoamButton.Left => (down ? 0x0002u : 0x0004u, 0u),
            RoamButton.Right => (down ? 0x0008u : 0x0010u, 0u),
            RoamButton.Middle => (down ? 0x0020u : 0x0040u, 0u),
            RoamButton.Back => (down ? 0x0080u : 0x0100u, 1u),
            _ => (down ? 0x0080u : 0x0100u, 2u),
        };
        SendMouse(flags, 0, 0, data);
    }

    public void InjectWheel(int dx, int dy)
    {
        if (dy != 0) SendMouse(0x0800 /* WHEEL */, 0, 0, unchecked((uint)dy));
        if (dx != 0) SendMouse(0x1000 /* HWHEEL */, 0, 0, unchecked((uint)dx));
    }

    public void SetShortcuts(RoamShortcuts shortcuts) => _hotkeys.Shortcuts = shortcuts;

    public void PauseHotkeys(bool paused) => _hotkeys.Paused = paused;

    /// <summary>A tap of VK 0xE8 (unassigned): Windows then doesn't treat the Win/Alt release as a lone press.</summary>
    void MaskModifierRelease()
    {
        SendKey(0xE8, 0, 0);
        SendKey(0xE8, 0, 0x0002);
    }

    public bool InjectKey(int usage, bool down)
    {
        if (RoamKeys.ToWindows(usage) is not { } k) return false;
        uint flags = down ? 0u : 0x0002u; // KEYEVENTF_KEYUP
        if (k.Extended) flags |= 0x0001;  // KEYEVENTF_EXTENDEDKEY
        if (k.ByVk) return SendKey(k.Vk, k.Scan, flags);
        return SendKey(0, k.Scan, flags | 0x0008 /* KEYEVENTF_SCANCODE: the target's own layout decides the character */);
    }

    public void FinishParkedDrag(bool cancel)
    {
        // A drop needs nothing: the physical button-up passed through onto the drop catcher. A cancel is Escape here.
        if (!cancel) return;
        SendKey(0, 0x01, 0x0008);
        SendKey(0, 0x01, 0x0008 | 0x0002);
    }

    bool SendMouse(uint flags, int dx, int dy, uint data)
    {
        var input = new INPUT { type = 0 };
        input.u.mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags, dwExtraInfo = Marker };
        return Sent(SendInput(1, &input, sizeof(INPUT)), "mouse");
    }

    bool SendKey(ushort vk, ushort scan, uint flags)
    {
        var input = new INPUT { type = 1 };
        input.u.ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags, dwExtraInfo = Marker };
        return Sent(SendInput(1, &input, sizeof(INPUT)), "key");
    }

    /// <summary>§12.2: SendInput returning 0 → log GetLastError (at most every 5 s, with the count since; never what was typed).</summary>
    bool Sent(uint inserted, string what)
    {
        if (inserted != 0) return true;
        var error = Marshal.GetLastPInvokeError();
        var n = Interlocked.Increment(ref _failures);
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _lastFailureLog);
        if (now - last >= 5000 && Interlocked.CompareExchange(ref _lastFailureLog, now, last) == last)
        {
            Interlocked.Exchange(ref _failures, 0);
            try { Log?.Invoke($"Roam: SendInput ({what}) failed, error {error} ({n} since the last note)"); } catch { }
        }
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _mode = (int)RoamInputMode.Off;
        if (_threadId != 0) PostThreadMessageW(_threadId, WM_QUIT, 0, 0);
        _events.Writer.TryComplete();
        if (ReferenceEquals(s_current, this)) s_current = null;
    }

    // ---------------- Win32 ----------------

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam;
        public nint lParam;
        public uint time;
        public POINT pt;
        public uint lPrivate;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT
    {
        public ushort wVk, wScan;
        public uint dwFlags, time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct INPUT
    {
        public uint type;
        public INPUTUNION u;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public delegate* unmanaged<nint, uint, nint, nint, nint> lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public char* lpszMenuName;
        public char* lpszClassName;
        public nint hIconSm;
    }

    [LibraryImport("user32.dll")] private static partial nint SetWindowsHookExW(int idHook, delegate* unmanaged<int, nint, nint, nint> lpfn, nint hmod, uint threadId);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnhookWindowsHookEx(nint hhk);
    [LibraryImport("user32.dll")] private static partial nint CallNextHookEx(nint hhk, int code, nint wParam, nint lParam);
    [LibraryImport("user32.dll")] private static partial int GetMessageW(out MSG msg, nint hwnd, uint min, uint max);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PeekMessageW(out MSG msg, nint hwnd, uint min, uint max, uint remove);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool TranslateMessage(in MSG msg);
    [LibraryImport("user32.dll")] private static partial nint DispatchMessageW(in MSG msg);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PostThreadMessageW(uint thread, uint msg, nint wParam, nint lParam);
    [LibraryImport("kernel32.dll")] private static partial uint GetCurrentThreadId();
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint GetModuleHandleW(string? name);
    [LibraryImport("user32.dll")] private static partial ushort RegisterClassExW(WNDCLASSEXW* wc);
    [LibraryImport("user32.dll")] private static partial nint CreateWindowExW(uint exStyle, char* cls, char* name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint inst, nint param);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyWindow(nint hwnd);
    [LibraryImport("user32.dll")] private static partial nint DefWindowProcW(nint hwnd, uint msg, nint wParam, nint lParam);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint hwnd, int cmd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetCursorPos(int x, int y);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(out POINT p);
    [LibraryImport("user32.dll")] private static partial nint SetCursor(nint cursor);
    [LibraryImport("user32.dll")] private static partial int ShowCursor(int show);
    [LibraryImport("user32.dll")] private static partial int GetSystemMetrics(int index);
    [LibraryImport("user32.dll", SetLastError = true)] private static partial uint SendInput(uint count, INPUT* inputs, int size);
    [LibraryImport("user32.dll")] private static partial uint MapVirtualKeyW(uint code, uint mapType);
    [LibraryImport("user32.dll")] private static partial nint SetThreadDpiAwarenessContext(nint context);
}

/// <summary>Hands the hook thread's queued events to the engine, in order, on one background task.</summary>
static class RoamInputPump
{
    public static async Task RunAsync(ChannelReader<RoamInput> reader, Action<RoamInput> raise)
    {
        while (await reader.WaitToReadAsync().ConfigureAwait(false))
        {
            while (reader.TryRead(out var e)) raise(e);
        }
    }
}
