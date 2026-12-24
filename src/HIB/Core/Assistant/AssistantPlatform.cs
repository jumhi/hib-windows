// H.I.B assistant on a computer (docs/SPACE.md §20): what it needs from the operating system, kept thin so everything above
// it runs against fakes. Mouse and keys go through IDesktopControl, like the phone's remote.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace HIB.Core.Assistant;

public interface IAssistantPlatform : IDisposable
{
    /// <summary>False where the assistant can't use this computer at all (other systems).</summary>
    bool IsAvailable { get; }
    /// <summary>Locked, or a Windows security prompt is up.</summary>
    bool IsLocked();
    IReadOnlyList<AssistantDisplay> Displays();
    /// <summary>The windows someone could switch to, front one marked. Titles and program names only.</summary>
    IReadOnlyList<AssistantWindow> Windows();
    /// <summary>Everything the Start menu can open, Store apps included.</summary>
    IReadOnlyList<InstalledApp> Installed();
    /// <summary>A JPEG of the whole display at this size; null when Windows won't give one now.</summary>
    byte[]? Capture(AssistantDisplay display, int w, int h);
    /// <summary>What UI Automation sees in this window, or nothing when it takes longer than <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<ScreenElement>> ElementsAsync(AssistantWindow window, TimeSpan limit);
    /// <summary>Is the keyboard in a password field? Null when it can't be told in time.</summary>
    Task<bool?> PasswordFocusedAsync(TimeSpan limit);
    /// <summary>
    /// False when Windows wouldn't let H.I.B's clicks (at this desktop pixel) or keys (null: the front window) through:
    /// that app runs as administrator.
    /// </summary>
    bool CanReach((int X, int Y)? point);
    /// <summary>The window at this desktop pixel, or the one the keyboard goes to (null). Null: the desktop, or none.</summary>
    AssistantWindow? WindowAt((int X, int Y)? point) => null;
    /// <summary>How far this window goes from where it is now, and whether that point of it can be seen; the answer is null when it is closed. Null: can't be told.</summary>
    Func<(int Dx, int Dy, bool Seen)?>? Follow(AssistantWindow window, (int X, int Y) point) => null;
    /// <summary>
    /// The words of the button at this desktop pixel, or of the button that has the focus (null), and whether the field with the focus
    /// looks something up. What is written in a field is never read. Empty when it takes longer than <paramref name="limit"/>.
    /// </summary>
    Task<(string Label, bool Search, string Role)> UnderAsync((int X, int Y)? point, TimeSpan limit) => Task.FromResult(("", false, ""));
    /// <summary>Is the window at this desktop pixel, or the one the keyboard goes to (null), one of H.I.B's own?</summary>
    bool IsOwn((int X, int Y)? point) => false;
    bool Launch(InstalledApp app);
    bool Activate(AssistantWindow window);
    bool OpenPage(string url);
    /// <summary>Calls back for every movement, click or key made by real hands until disposed (injected input doesn't count).</summary>
    IDisposable WatchHands(Action moved);
}

public sealed class NullAssistantPlatform : IAssistantPlatform
{
    sealed class Nothing : IDisposable { public void Dispose() { } }

    public bool IsAvailable => false;
    public bool IsLocked() => false;
    public IReadOnlyList<AssistantDisplay> Displays() => Array.Empty<AssistantDisplay>();
    public IReadOnlyList<AssistantWindow> Windows() => Array.Empty<AssistantWindow>();
    public IReadOnlyList<InstalledApp> Installed() => Array.Empty<InstalledApp>();
    public byte[]? Capture(AssistantDisplay display, int w, int h) => null;
    public Task<IReadOnlyList<ScreenElement>> ElementsAsync(AssistantWindow window, TimeSpan limit) => Task.FromResult<IReadOnlyList<ScreenElement>>(Array.Empty<ScreenElement>());
    public Task<bool?> PasswordFocusedAsync(TimeSpan limit) => Task.FromResult<bool?>(null);
    public bool CanReach((int X, int Y)? point) => true;
    public bool Launch(InstalledApp app) => false;
    public bool Activate(AssistantWindow window) => false;
    public bool OpenPage(string url) => false;
    public IDisposable WatchHands(Action moved) => new Nothing();
    public void Dispose() { }
}

public sealed class AssistantOptions
{
    public Func<IAssistantPlatform> Platform { get; set; } = DefaultPlatform;
    /// <summary>The files here (§20.4); null: this system has none to show.</summary>
    public Func<IAssistantFileSource?> Files { get; set; } = () => OperatingSystem.IsWindows() ? new Windows.WindowsFileSource() : null;
    /// <summary>A run that says nothing for this long ends by itself.</summary>
    public TimeSpan Quiet { get; set; } = TimeSpan.FromSeconds(90);
    /// <summary>How long real hands must have been still before the assistant goes on.</summary>
    public TimeSpan HandsStill { get; set; } = TimeSpan.FromSeconds(1.5);
    /// <summary>How long one op waits for hands before it answers <c>busy</c>.</summary>
    public TimeSpan HandsWait { get; set; } = TimeSpan.FromSeconds(60);
    /// <summary>How long an asked computer may take (it may be waiting for someone's hands).</summary>
    public TimeSpan ReplyTimeout { get; set; } = TimeSpan.FromSeconds(75);
    /// <summary>`give` answers when the file has arrived, which takes as long as it takes; a link that goes away ends the wait at once.</summary>
    public TimeSpan GiveTimeout { get; set; } = TimeSpan.FromMinutes(30);
    /// <summary>The computer that began a run may be off the link this long before the run ends.</summary>
    public TimeSpan OwnerAway { get; set; } = TimeSpan.FromSeconds(10);
    /// <summary>An opened app gets at least this long to come up, and at most <see cref="OpenWait"/>.</summary>
    public TimeSpan OpenSettle { get; set; } = TimeSpan.FromSeconds(0.9);
    public TimeSpan OpenWait { get; set; } = TimeSpan.FromSeconds(4);
    public TimeSpan ElementsLimit { get; set; } = TimeSpan.FromSeconds(1.2);
    public TimeSpan UnderLimit { get; set; } = TimeSpan.FromSeconds(0.4);
    public TimeSpan PasswordLimit { get; set; } = TimeSpan.FromSeconds(1);
    /// <summary>The short pauses between moving, pressing and letting go (tests: none).</summary>
    public Func<int, Task> Pause { get; set; } = ms => Task.Delay(ms);

    static IAssistantPlatform DefaultPlatform()
    {
        if (OperatingSystem.IsWindows())
        {
            try { return new Windows.WindowsAssistantPlatform(); }
            catch { /* fall through */ }
        }
        return new NullAssistantPlatform();
    }
}
