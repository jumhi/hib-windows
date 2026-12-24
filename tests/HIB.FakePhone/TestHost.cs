using HIB.Core;
using HIB.Core.Phone;

namespace HIB.FakePhone;

static class TestSetup
{
    /// <summary>On Windows Setup would really start the exe it is given; the ones here are a few letters of text.</summary>
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Begin() => HIB.Core.Install.Installer.Instead = _ => new(HIB.Services.CheckResult.Ok, "ok");
}

/// <summary>In-memory clipboard standing in for the desktop clipboard.</summary>
public sealed class FakeClipboard : IClipboardBridge
{
    public string? Text;
    public byte[]? Image;
    public int Sets;
    /// <summary>Like Windows: a sequence number that moves on every change (false = no counter, content compare only).</summary>
    public bool CountChanges;
    uint _count = 1;
    /// <summary>The next N reads / writes fail like a clipboard held open by another app.</summary>
    public int FailReads;
    public int FailWrites;
    public int Reads;
    /// <summary>How long a read takes (a busy UI thread).</summary>
    public TimeSpan ReadDelay = TimeSpan.Zero;

    /// <summary>The user copies text here (Ctrl+C): the content and the counter change.</summary>
    public void Copy(string text)
    {
        (Text, Image, Files, Html, Secret) = (text, null, null, null, false);
        _count++;
    }

    public async Task<string?> GetTextAsync()
    {
        Interlocked.Increment(ref Reads);
        if (ReadDelay > TimeSpan.Zero) await Task.Delay(ReadDelay);
        if (FailReads > 0)
        {
            FailReads--;
            throw new InvalidOperationException("OpenClipboard failed (busy)");
        }
        return Text;
    }

    public Task<byte[]?> GetImagePngAsync() => Task.FromResult(Image);

    public Task SetTextAsync(string text)
    {
        if (FailWrites > 0)
        {
            FailWrites--;
            throw new InvalidOperationException("OpenClipboard failed (busy)");
        }
        (Text, Image, Files, Html, Secret) = (text, null, null, null, false); Sets++; _count++;
        return Task.CompletedTask;
    }

    public Task SetImageAsync(byte[] imageBytes)
    {
        if (FailWrites > 0)
        {
            FailWrites--;
            throw new InvalidOperationException("OpenClipboard failed (busy)");
        }
        Image = imageBytes; Text = null; Sets++; _count++;
        return Task.CompletedTask;
    }

    public IReadOnlyList<string>? Files;
    public string? Html;
    public bool Secret;
    public Task<(string? Html, bool Secret)> AboutAsync() => Task.FromResult((Html, Secret));
    public async Task SetRichAsync(string text, string? html, bool secret) { await SetTextAsync(text); (Html, Secret) = (html, secret); }
    public Task<IReadOnlyList<string>?> GetFilesAsync() => Task.FromResult(Files);
    public void CopyFiles(params string[] paths) { (Files, Text, Image, Html, Secret) = (paths, null, null, null, false); _count++; }

    public Task<bool> SetFilesAsync(IReadOnlyList<string> paths)
    {
        (Files, Text, Image) = (paths, null, null);
        Sets++;
        _count++;
        return Task.FromResult(true);
    }

    public Task ClearAsync() { (Files, Text, Image) = (null, null, null); _count++; return Task.CompletedTask; }

    public uint? ChangeCount => CountChanges ? _count : null;
}

/// <summary>
/// Starts an in-process desktop core on a test port (HIB_PORT base, default 16996) with
/// discovery off and a throw-away data/downloads directory.
/// </summary>
public sealed class TestHost : IAsyncDisposable
{
    static int _nextPort = int.TryParse(Environment.GetEnvironmentVariable("HIB_PORT"), out var p) ? p : 16996;

    public TestHost(TimeSpan? pingInterval = null, TimeSpan? activityTimeout = null, string? name = null,
        HIB.Core.Space.SpaceOptions? space = null, string? root = null, HIB.Core.Roam.RoamOptions? roam = null,
        Func<HIB.Core.Act.IDesktopControl>? desktop = null, Func<HIB.Core.Act.ISystemStats>? stats = null, TimeSpan? deckInterval = null,
        HIB.Core.Remote.PhoneRemoteOptions? remote = null, HIB.Core.Assistant.AssistantOptions? assistant = null,
        Func<HIB.Core.Guard.IGuardSystem>? guard = null, HIB.Core.Wake.WakeOptions? wake = null, HIB.Core.Files.FilesOptions? shared = null, HIB.Core.Music.MusicOptions? music = null)
    {
        Root = root ?? Path.Combine(Path.GetTempPath(), "hib-tests", Guid.NewGuid().ToString("N")[..8]);
        Downloads = Path.Combine(Root, "Downloads");
        Directory.CreateDirectory(Downloads);
        var port = NextFreePort();
        Core = new HibCore(new HibCoreOptions
        {
            DataDir = Path.Combine(Root, "data"),
            Port = port,
            EnableDiscovery = false,
            DownloadsDir = () => Downloads,
            PingInterval = pingInterval,
            ActivityTimeout = activityTimeout,
            Space = space ?? new HIB.Core.Space.SpaceOptions(),
            // Tests never capture or inject real input, nor touch Mouse Keys, keep the PC awake or lock it.
            Roam = WithoutSystem(roam ?? new HIB.Core.Roam.RoamOptions { Platform = () => new HIB.Core.Roam.NullRoamPlatform() }),
            // …nor press keys, lock the screen or change the volume (Point to act, SPACE.md §11.3).
            Desktop = desktop ?? (() => new HIB.Core.Act.NullDesktopControl()),
            Stats = stats ?? (() => new HIB.Core.Act.SystemStats()),
            DeckInterval = deckInterval,
            // …nor capture the screen, keep the PC awake or watch its focus (Phone Remote, SPACE.md §15).
            Remote = remote ?? new HIB.Core.Remote.PhoneRemoteOptions
            {
                Pipelines = () => new HIB.Core.Remote.NullScreenPipelineFactory(),
                System = () => new HIB.Core.Remote.NullRemoteSystem(),
                TailscaleAddrs = () => Array.Empty<string>(),
            },
            // …nor look for a guard, nor send a wake-up call into this network (§23).
            Guard = guard ?? (() => new HIB.Core.Guard.NoGuardSystem()),
            Wake = wake ?? new HIB.Core.Wake.WakeOptions { System = () => new FakeWakeSystem { Nets = [] } },
            // …nor are this computer's own folders shown, or anything in them opened (§35).
            Shared = shared ?? new HIB.Core.Files.FilesOptions { Usual = () => [], Open = _ => false, Show = _ => false },
            // …nor is what plays here read, stopped, muted or listened to (§34).
            Music = music ?? new HIB.Core.Music.MusicOptions { Source = () => new HIB.Core.Music.NoMusicSource(), Sound = () => new HIB.Core.Music.NoSoundSystem(), Open = _ => { } },
            // …nor does an assistant use the real screen, mouse or keys (SPACE.md §20).
            Assistant = assistant ?? new HIB.Core.Assistant.AssistantOptions { Platform = () => new HIB.Core.Assistant.NullAssistantPlatform(), Files = () => null },
        });
        Core.Settings.DesktopName = name ?? "Haitham’s PC & Co?=x+y";
        Core.Settings.Save();
        Clipboard = new FakeClipboard();
        Core.AttachClipboard(Clipboard, TimeSpan.FromMilliseconds(200));
        Core.Start();
    }

    /// <summary>The real system services (SPACE.md §12) are replaced unless the test brought its own fake.</summary>
    static HIB.Core.Roam.RoamOptions WithoutSystem(HIB.Core.Roam.RoamOptions o)
    {
        if (o.System.Method == ((Func<HIB.Core.Roam.IRoamSystem>)HIB.Core.Roam.RoamSystems.CreateDefault).Method)
            o.System = () => new HIB.Core.Roam.NullRoamSystem();
        return o;
    }

    static int NextFreePort()
    {
        while (true)
        {
            var port = Interlocked.Increment(ref _nextPort) - 1;
            try
            {
                var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Any, port);
                probe.Start();
                probe.Stop();
                return port;
            }
            catch (System.Net.Sockets.SocketException) { /* in use (e.g. a running H.I.B on 16996) */ }
        }
    }

    public string Root { get; }
    public string Downloads { get; }
    public HibCore Core { get; }
    public FakeClipboard Clipboard { get; }

    public async Task<FakePhone> ConnectPhoneAsync(bool handshake = true)
    {
        var phone = new FakePhone(Core.BuildQr());
        await phone.ConnectAsync();
        if (handshake)
        {
            await phone.SendDeviceAsync();
            await phone.WaitForAsync("macInfo");
        }
        return phone;
    }

    /// <summary>Keep the data folder on dispose (to restart a core on it).</summary>
    public bool KeepRoot { get; set; }

    public ValueTask DisposeAsync()
    {
        Core.Dispose();
        if (!KeepRoot) try { Directory.Delete(Root, true); } catch { }
        return ValueTask.CompletedTask;
    }
}

public static class Eventually
{
    public static async Task<bool> TrueAsync(Func<bool> cond, TimeSpan? timeout = null)
    {
        var until = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (DateTime.UtcNow < until)
        {
            if (cond()) return true;
            await Task.Delay(50);
        }
        return cond();
    }
}
