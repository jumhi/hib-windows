using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HIB.Core.Guard;
using HIB.Core.Link;
using HIB.Core.Roam;
using HIB.Core.Space;
using HIB.Core.Wake;
using HIB.ViewModels;

namespace HIB.FakePhone;

sealed class FakeWakeSystem : IWakeSystem
{
    public List<WakeNet> Nets = [new("02:AA:BB:CC:DD:01", "cable", "192.168.1.20", "255.255.255.0", true)];
    public string Can = "yes", Why = "";
    public bool SendsOk = true;
    public TimeSpan? Slept = TimeSpan.FromSeconds(40);
    public readonly ConcurrentQueue<(byte[] Packet, string To)> Sent = new();
    public (IReadOnlyList<WakeNet>, string, string) Read() => (Nets.ToList(), Can, Why);
    public Task<bool> SendAsync(byte[] packet, IReadOnlyList<System.Net.IPAddress> to, CancellationToken ct) { Sent.Enqueue((packet, string.Join(" ", to))); return Task.FromResult(SendsOk); }
    public Task<TimeSpan?> SleepAsync(TimeSpan longest) => Task.FromResult(Slept);
}

/// <summary>A guard on "this PC" without Windows: the real book, pairing, unlocking and server behind pipes in memory.</summary>
sealed class FakeGuard : IGuardSystem, IGuardSetupActions, IDisposable
{
    public readonly GuardServerTests.Setup Setup = new();
    public readonly GuardLocal Local;
    public bool Managed, Installed, Yes = true;
    public string Password = "right";
    public int Installs;
    public Action<string>? Opened;
    readonly List<Stream> _ends = [];
    event Action? Tell;

    public FakeGuard()
    {
        Local = new(Setup.Book, new(Setup.Book), HIB.Core.Install.InstallLayout.AppVersion)
        {
            Driver = () => Setup.Server.Driver, Front = () => Setup.Desk.State.Front, Unlock = Setup.Unlock, Stop = Setup.Server.Stop, User = () => "Test", RightPassword = p => new string(p) == Password ? "Test" : null,
        };
        Setup.Book.Changed += () => Tell?.Invoke();
        Setup.Server.DriverChanged += () => Tell?.Invoke();
        Setup.Unlock.Changed += () => Tell?.Invoke();
    }

    static (Stream Mine, Stream Yours) Pipe()
    {
        var name = "hib-test-" + Guid.NewGuid().ToString("N")[..12];
        var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var waiting = server.WaitForConnectionAsync();
        client.Connect(5000);
        waiting.Wait(5000);
        return (server, client);
    }

    // the app's side
    public bool IsAvailable => true;
    public bool IsManaged() => Managed;
    public bool IsInstalled() => Installed;
    public Stream? Call()
    {
        if (!Installed) return null;
        var (mine, yours) = Pipe();
        _ends.Add(mine);
        async Task Say() { try { await GuardTalk.SayAsync(mine, Local.Status()); } catch { } }
        Tell += () => _ = Say();
        _ = Task.Run(async () => { await Say(); while (await GuardTalk.HearAsync(mine) is { } m) Local.FromAnyone(m); });
        return yours;
    }
    public bool OpenSetup(string pipe) { if (Yes) Opened?.Invoke(pipe); return Yes; }

    // the window's side
    public bool IsCurrent => Installed;
    public void Install(Action<string> step) { step("Copying"); Installs++; Installed = true; }
    public void Remove() { Installed = false; foreach (var e in _ends) e.Dispose(); }
    public Stream? CallAdmin()
    {
        var (mine, yours) = Pipe();
        _ends.Add(mine);
        _ = Task.Run(async () =>
        {
            try
            {
                while (await GuardFrames.ReadAsync(mine, 65536, default) is { } body)
                    await GuardTalk.SayAsync(mine, GuardTalk.ReadPassword(body) is { } p ? Local.TakePassword(p.Device, p.Computer, p.Password) : Local.FromAdmin(GuardLocal.Parse(body)!));
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        });
        return yours;
    }
    public string[] SleepingAdapters() => ["Test card"];
    public void LetAdaptersWake() { }
    public void Dispose() { foreach (var e in _ends) e.Dispose(); Setup.Dispose(); }
}

/// <summary>SPACE.md §23.3, §23.5: allowing a device from offer to line, and unlocking with a finger.</summary>
public class GuardHostTests
{
    static CancellationToken Ct => TestContext.Current.CancellationToken;
    static Task<bool> Soon(Func<bool> what, int seconds = 8) => Eventually.TrueAsync(what, TimeSpan.FromSeconds(seconds));

    static async Task<(TestHost Pc, TestHost Mac)> LinkedAsync(FakeGuard guard, FakeWakeSystem? wakePc = null, FakeWakeSystem? wakeMac = null, FakeRoamPlatform? pcInput = null, HIB.Core.Remote.PhoneRemoteOptions? remote = null, FakeDesktopControl? control = null)
    {
        WakeOptions Wake(FakeWakeSystem? s) => new() { System = () => s ?? new FakeWakeSystem { Nets = [] }, PacketGap = TimeSpan.FromMilliseconds(5), Longest = TimeSpan.FromSeconds(1), TestAnswer = TimeSpan.FromSeconds(3), Between = TimeSpan.FromMilliseconds(100) };
        var pc = new TestHost(name: "Desk-PC", space: RoamTests.FastSpace(), guard: () => guard, wake: Wake(wakePc), remote: remote, desktop: control is null ? null : () => control);
        var mac = new TestHost(name: "Other", space: RoamTests.FastSpace(), wake: Wake(wakeMac));
        foreach (var h in new[] { pc, mac }) h.Core.SpaceEngine.SetSpaceKey(RoamTests.SpaceKey);
        pc.Core.SpaceEngine.RememberPeer("Other", "Other", "mac", ["127.0.0.1"], mac.Core.Link.Port);
        mac.Core.SpaceEngine.RememberPeer("Desk-PC", "Desk-PC", "windows", ["127.0.0.1"], pc.Core.Link.Port);
        Assert.True(await Soon(() => pc.Core.Bus.Has("Other") && mac.Core.Bus.Has("Desk-PC")));
        return (pc, mac);
    }

    /// <summary>The window as Program opens it, on the pipe H.I.B made.</summary>
    static TaskCompletionSource<GuardSetupViewModel> Window(FakeGuard guard)
    {
        var shown = new TaskCompletionSource<GuardSetupViewModel>();
        guard.Opened = name => _ = Task.Run(() =>
        {
            var hib = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            hib.Connect(5000);
            var vm = new GuardSetupViewModel(guard, hib) { Patience = TimeSpan.FromSeconds(20) };
            _ = vm.StartAsync();
            shown.SetResult(vm);
        });
        return shown;
    }

    [Fact]
    public async Task Whoever_starts_it_is_asked_first_whether_they_are_at_this_PC()
    {
        using var guard = new FakeGuard();
        var (pc, mac) = await LinkedAsync(guard);
        await using var _1 = pc; await using var _2 = mac;
        var vm = new PhoneRemoteSettingsViewModel(pc.Core.Remote, () => [], pc.Core.Guard);
        await vm.OpenGuardCommand.ExecuteAsync(null);
        Assert.True(vm.AsksIfHere);
        Assert.False(pc.Core.Guard.IsWindowOpen); // nothing that can't be clicked from afar
        vm.NotHereCommand.Execute(null);
        Assert.False(vm.AsksIfHere);
    }

    [Fact]
    public async Task A_computer_is_allowed_and_types_over_the_line()
    {
        using var guard = new FakeGuard();
        var (pc, mac) = await LinkedAsync(guard);
        await using var _1 = pc; await using var _2 = mac;
        Assert.Equal(GuardStands.Off, pc.Core.Guard.Stands);
        Assert.True(await Soon(() => mac.Core.GuardsElsewhere.StateOf("Desk-PC") == "off"));

        GuardCompare? there = null;
        mac.Core.GuardsElsewhere.Compare += c => there = c;
        var window = Window(guard);
        var open = pc.Core.Guard.SetUpAsync();
        var vm = await window.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.True(await Soon(() => vm.IsList && vm.Devices.Any(d => d.CanAllow)));
        Assert.Equal(1, guard.Installs);
        await vm.Devices.Single().AllowCommand.ExecuteAsync(null);
        Assert.True(await Soon(() => vm.IsCompare && there is not null));
        Assert.Equal(vm.Digits.Replace(" ", ""), there!.Digits);

        // Nobody is allowed before a person said so.
        Assert.Empty(guard.Setup.Book.Devices);
        there.Answer(true);
        Assert.False(mac.Core.GuardsElsewhere.IsAllowedAt("Desk-PC"));
        await vm.MatchCommand.ExecuteAsync(null);
        Assert.Equal(("Other", "Other"), guard.Setup.Book.Devices.Select(d => (d.Id, d.Link)).Single());
        Assert.True(await Soon(() => pc.Core.Guard.Stands == GuardStands.Ready && mac.Core.GuardsElsewhere.IsAllowedAt("Desk-PC")));
        Assert.True(pc.Core.Remote.StayReachable); // on by itself with the guard

        // The line, with the kept key, from another port than usual.
        Assert.True(File.Exists(Directory.GetFiles(Path.Combine(mac.Root, "data"), "guard-*.bin").Single()));
        vm.DoneCommand.Execute(null);
        vm.Dispose();
        Assert.True(await open);
    }

    [Fact]
    public async Task Digits_that_differ_allow_nothing_and_a_silent_device_is_said_so()
    {
        using var guard = new FakeGuard();
        var (pc, mac) = await LinkedAsync(guard);
        await using var _1 = pc; await using var _2 = mac;
        var window = Window(guard);
        var open = pc.Core.Guard.SetUpAsync();
        using var vm = await window.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.True(await Soon(() => vm.IsList && vm.Devices.Any(d => d.CanAllow)));
        await vm.Devices.Single().AllowCommand.ExecuteAsync(null);
        Assert.True(await Soon(() => vm.IsCompare));
        await vm.NoMatchCommand.ExecuteAsync(null);
        Assert.True(vm.IsList);
        Assert.Empty(guard.Setup.Book.Devices);
        await vm.MatchCommand.ExecuteAsync(null); // too late
        Assert.Empty(guard.Setup.Book.Devices);

        // The other computer goes: its line stands there no more.
        await mac.DisposeAsync();
        Assert.True(await Soon(() => vm.Devices.Count == 0));
        Assert.True(vm.HasNoDevices);
    }

    [Fact]
    public async Task No_to_Windows_changes_nothing_and_a_managed_PC_isnt_offered_it()
    {
        using var guard = new FakeGuard { Yes = false };
        var (pc, mac) = await LinkedAsync(guard);
        await using var _1 = pc; await using var _2 = mac;
        Assert.False(await pc.Core.Guard.SetUpAsync());
        Assert.False(guard.Installed);

        using var managed = new FakeGuard { Managed = true, Installed = true };
        await using var work = new TestHost(name: "Work-PC", guard: () => managed);
        var asked = false;
        managed.Opened = _ => asked = true;
        Assert.Equal(GuardStands.Managed, work.Core.Guard.Stands);
        Assert.False(await work.Core.Guard.SetUpAsync());
        Assert.False(asked);
    }

    [Fact]
    public async Task The_mouse_takes_the_sealed_line_while_the_other_PC_is_locked_and_the_link_after()
    {
        using var guard = new GuardServerTests.Setup();
        await using var mac = new TestHost(name: "Other");
        using var devices = new GuardDevices(mac.Core.Bus, new MemoryVault(), () => "Other", _ => "127.0.0.1");
        // As it is after "They match": both sides hold the keys.
        using var d = guard.Allow("Other");
        var p = d.ExportParameters(true);
        var kept = new byte[32 + 65 + 65];
        p.D!.CopyTo(kept, 32 - p.D!.Length);
        GuardCrypto.Point(d).CopyTo(kept, 32);
        guard.Book.Point.CopyTo(kept, 97);
        var vault = new MemoryVault();
        vault.Write("Desk-PC", kept);
        using var bus = new LinkBus(mac.Core.Link, mac.Core.SpaceEngine);
        using var line = new GuardDevices(bus, vault, () => "Other", _ => "127.0.0.1");
        line.Known("Desk-PC", guard.Server.Port);
        line.Open("Desk-PC");
        Assert.True(await Soon(() => guard.Server.Lines == 1));
        Assert.True(await Soon(() => line.SendAsync("Desk-PC", RoamWire.Move, RoamWire.MoveData(10, 20)).Result));
        Assert.True(await line.SendAsync("Desk-PC", RoamWire.Key, RoamWire.KeyData(4, true)));
        Assert.False(await line.SendAsync("Desk-PC", RoamWire.Enter, [])); // the crossing itself stays on the link
        Assert.True(await Soon(() => guard.Desk.Has(GuardOrderKind.Key)));
        Assert.Equal("Other", guard.Server.Driver);
        Assert.DoesNotContain(guard.Lines, l => l.Contains("usage"));

        // Unlocked: the link again, and the guard lets go.
        guard.Desk.State = guard.Desk.State with { Desk = GuardState.AtUser };
        Assert.True(await Soon(() => guard.Server.Driver is null));
        Assert.False(await line.SendAsync("Desk-PC", RoamWire.Move, RoamWire.MoveData(1, 1)));
        // An administrator's window in front: the line.
        guard.Desk.State = guard.Desk.State with { Admin = true };
        Assert.True(await Soon(() => line.SendAsync("Desk-PC", RoamWire.Move, RoamWire.MoveData(1, 1)).Result));
        line.Close("Desk-PC");
        Assert.True(await Soon(() => guard.Server.Lines == 0));
    }

    [Fact]
    public async Task What_is_typed_at_once_waits_for_the_line_and_never_goes_another_way()
    {
        using var guard = new GuardServerTests.Setup();
        await using var mac = new TestHost(name: "Other");
        using var d = guard.Allow("Other");
        var p = d.ExportParameters(true);
        var kept = new byte[162];
        p.D!.CopyTo(kept, 32 - p.D!.Length);
        GuardCrypto.Point(d).CopyTo(kept, 32);
        guard.Book.Point.CopyTo(kept, 97);
        var vault = new MemoryVault();
        vault.Write("Desk-PC", kept);
        using var bus = new LinkBus(mac.Core.Link, mac.Core.SpaceEngine);
        using var line = new GuardDevices(bus, vault, () => "Other", _ => "127.0.0.1");
        line.Known("Desk-PC", guard.Server.Port, shut: true);
        line.Open("Desk-PC");
        Assert.True(await line.SendAsync("Desk-PC", RoamWire.Key, RoamWire.KeyData(4, true))); // at once, before the line is there
        Assert.True(await Soon(() => guard.Desk.Has(GuardOrderKind.Key)));
        line.Close("Desk-PC");

        // Nobody answers: a key is lost rather than sent over the link; the mouse may move. At an open PC nobody waits.
        line.Known("Desk-PC", 1, shut: true);
        line.Open("Desk-PC");
        Assert.True(await line.SendAsync("Desk-PC", RoamWire.Key, RoamWire.KeyData(4, true)));
        line.Known("Desk-PC", 1);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(await line.SendAsync("Desk-PC", RoamWire.Key, RoamWire.KeyData(4, true)));
        Assert.True(clock.ElapsedMilliseconds < 1000);
        line.Close("Desk-PC");

        // On an open PC without a line, and then it locks: held back too, but only where this computer was allowed.
        line.Known("Desk-PC", guard.Server.Port);
        Assert.False(await line.SendAsync("Desk-PC", RoamWire.Key, RoamWire.KeyData(5, true)));
        var before = guard.Desk.Done.Count(o => o.Kind == GuardOrderKind.Key);
        line.Known("Desk-PC", guard.Server.Port, shut: true);
        Assert.True(await line.SendAsync("Desk-PC", RoamWire.Key, RoamWire.KeyData(5, true)));
        Assert.True(await Soon(() => guard.Desk.Done.Count(o => o.Kind == GuardOrderKind.Key) == before + 1));
        line.Known("Other-PC", guard.Server.Port, shut: true);
        Assert.False(await line.SendAsync("Other-PC", RoamWire.Key, RoamWire.KeyData(5, true)));
        // Stop was pressed there: nothing typed goes another way either.
        guard.Desk.PressStop();
        Assert.True(await Soon(() => line.SendAsync("Desk-PC", RoamWire.Move, RoamWire.MoveData(1, 1)).Result == false));
        Assert.True(await line.SendAsync("Desk-PC", RoamWire.Key, RoamWire.KeyData(5, true)));
    }

    [Fact]
    public async Task Linked_devices_hear_what_is_in_front_also_without_a_guard()
    {
        using var guard = new FakeGuard { Installed = true };
        var (pc, mac) = await LinkedAsync(guard);
        await using var _1 = pc; await using var _2 = mac;
        var heard = new ConcurrentQueue<string>();
        mac.Core.Bus.Heard += (_, t, d) => { if (t == "guardState") heard.Enqueue(d.GetProperty("state").GetString() + " " + d.GetProperty("desk").GetString()); };
        Assert.True(await Soon(() => pc.Core.Guard.Stands == GuardStands.Ready));
        guard.Setup.Desk.State = guard.Setup.Desk.State with { Desk = GuardState.AtUser };
        Assert.True(await Soon(() => pc.Core.Guard.Desk == "user"));
        guard.Setup.Desk.State = guard.Setup.Desk.State with { Admin = true };
        Assert.True(await Soon(() => heard.LastOrDefault() == "ready uac"));
        guard.Setup.Desk.State = guard.Setup.Desk.State with { Admin = false };
        Assert.True(await Soon(() => heard.LastOrDefault() == "ready user"));
        pc.Core.Guard.ReportLock(true); // Windows' own word comes before the guard's
        Assert.True(await Soon(() => heard.LastOrDefault() == "ready lock"));
        pc.Core.Guard.ReportLock(false);
        Assert.True(await Soon(() => heard.LastOrDefault() == "ready user"));

        using var none = new FakeGuard();
        var (pc2, mac2) = await LinkedAsync(none);
        await using var _3 = pc2; await using var _4 = mac2;
        mac2.Core.Bus.Heard += (_, t, d) => { if (t == "guardState") heard.Enqueue(d.GetProperty("state").GetString() + " " + d.GetProperty("desk").GetString()); };
        pc2.Core.Guard.ReportLock(true);
        Assert.True(await Soon(() => heard.LastOrDefault() == "off lock"));
    }

    [Fact]
    public async Task A_finger_opens_the_PC_and_three_wrong_passwords_forget_it()
    {
        using var s = new GuardServerTests.Setup();
        using var d = s.Allow("Phone");
        using var phone = await s.Connect("Phone", d);
        using var finger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var key = Convert.ToBase64String(finger.ExportSubjectPublicKeyInfo());

        // Not asked for: refused, whoever sends it.
        await phone.Say(new JsonObject { ["t"] = "unlockEnroll", ["publicKey"] = key }.ToJsonString());
        Assert.True(await Soon(() => phone.Said("unlockEnrollResult") is { } r && !r["ok"]!.GetValue<bool>()));
        s.Unlock.Expect("Other", "PC", "Test", "geheim".ToCharArray());
        Assert.False(s.Unlock.Enrol("Phone", key));
        s.Unlock.Expect("Phone", "PC", "Test", "geheim".ToCharArray());
        await phone.Say(new JsonObject { ["t"] = "unlockEnroll", ["publicKey"] = key }.ToJsonString());
        Assert.True(await Soon(() => phone.Said("unlockEnrollResult")!["ok"]!.GetValue<bool>()));
        Assert.True(await Soon(() => phone.State!["unlock"]!.GetValue<bool>()));

        var now = s.Desk.State;
        Assert.Equal("notSetUp", s.Unlock.Ask("Other", now).Error);
        Assert.Equal("notLocked", s.Unlock.Ask("Phone", now with { Desk = GuardState.AtUser }).Error);
        Assert.Equal("notLocked", s.Unlock.Ask("Phone", now with { Desk = GuardState.AtUac }).Error);
        await phone.Say("""{"t":"unlockRequest"}""");
        Assert.True(await Soon(() => phone.Said("unlockChallenge") is not null));
        Assert.Equal("busy", s.Unlock.Ask("Phone", now).Error);
        var nonce = phone.Said("unlockChallenge")!["nonce"]!.GetValue<string>();
        string Sign(string pc, string n) => Convert.ToBase64String(finger.SignData(Encoding.UTF8.GetBytes($"hib-unlock-v1|{pc}|{n}"), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        _ = Task.Run(async () => { while (!s.Desk.Has(GuardOrderKind.Password)) await Task.Delay(10); s.Desk.State = s.Desk.State with { Desk = GuardState.AtUser }; }, Ct);
        await phone.Say(new JsonObject { ["t"] = "unlockApprove", ["nonce"] = nonce, ["sig"] = Sign("PC", nonce) }.ToJsonString());
        Assert.True(await Soon(() => phone.Said("unlockResult") is { } r && r["ok"]!.GetValue<bool>()));
        Assert.True(s.Desk.Has(GuardOrderKind.Password, "geheim"));
        Assert.DoesNotContain(s.Lines, l => l.Contains("geheim") || l.Contains(nonce));
        Assert.DoesNotContain(phone.Got, f => Encoding.UTF8.GetString(f).Contains("geheim"));
    }

    [Fact]
    public void Each_nonce_is_good_once_and_only_for_its_phone_and_PC()
    {
        var at = DateTime.UtcNow;
        var vault = new MemoryVault();
        var u = new GuardUnlock(vault, () => at);
        var locked = new GuardState(GuardState.AtLock, false, "Test", []);
        using var finger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var big = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        string Sign(ECDsa k, string pc, string n) => Convert.ToBase64String(k.SignData(Encoding.UTF8.GetBytes($"hib-unlock-v1|{pc}|{n}"), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        string Nonce() { at += TimeSpan.FromSeconds(6); return u.Ask("Phone", locked).Nonce!; }
        u.Expect("Phone", "PC", "Test", "a".ToCharArray());
        Assert.False(u.Enrol("Phone", Convert.ToBase64String(big.ExportSubjectPublicKeyInfo())));
        Assert.False(u.Enrol("Phone", "no key"));
        at += TimeSpan.FromMinutes(3);
        Assert.False(u.Enrol("Phone", Convert.ToBase64String(finger.ExportSubjectPublicKeyInfo()))); // too late
        u.Expect("Phone", "PC", "Test", "a".ToCharArray());
        Assert.True(u.Enrol("Phone", Convert.ToBase64String(finger.ExportSubjectPublicKeyInfo())));

        var n = Nonce();
        Assert.Equal("badSignature", u.Approve("Phone", n, Sign(other, "PC", n), locked).Error);
        Assert.Equal("expired", u.Approve("Phone", n, Sign(finger, "PC", n), locked).Error); // the wrong try used it up
        n = Nonce();
        Assert.Equal("badSignature", u.Approve("Phone", n, Sign(finger, "Another PC", n), locked).Error);
        n = Nonce();
        at += TimeSpan.FromSeconds(31);
        Assert.Equal("expired", u.Approve("Phone", n, Sign(finger, "PC", n), locked).Error);
        n = Nonce();
        Assert.Equal("failed", u.Approve("Phone", n, Sign(finger, "PC", n), locked with { User = "Somebody else" }).Error);

        for (var i = 0; i < 3; i++)
        {
            Assert.True(u.IsReady);
            n = Nonce();
            Assert.Equal("a", new string(new GuardUnlock(vault, () => at).IsReady ? u.Approve("Phone", n, Sign(finger, "PC", n), locked).Password! : []));
            Assert.Equal("busy", u.Ask("Phone", locked).Error);
            u.Done(false);
        }
        Assert.False(u.IsReady);
        Assert.Null(vault.Read("password"));
        Assert.Null(vault.Read("unlock"));
    }

    [Fact]
    public async Task The_window_takes_the_password_and_waits_for_the_finger()
    {
        using var guard = new FakeGuard { Installed = true };
        var d = guard.Setup.Allow("phone-1");
        guard.Setup.Book.Allow(new("phone-1", "My phone", GuardCrypto.Point(d), SpaceIds.Phone));
        await using var pc = new TestHost(name: "Desk-PC", guard: () => guard);
        await using var phone = new FakePhone(pc.Core.BuildQr()) { Name = "My phone" };
        await phone.ConnectAsync();
        await phone.SendDeviceAsync();
        var window = Window(guard);
        var open = pc.Core.Guard.SetUpAsync();
        using var vm = await window.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.True(await Soon(() => vm.IsList && vm.Devices.Any(x => x.CanFinger)));
        Assert.Equal(0, guard.Installs);
        vm.Devices.Single().FingerCommand.Execute(null);
        Assert.True(vm.IsPassword);
        vm.Password = "wrong";
        await vm.SavePasswordCommand.ExecuteAsync(null);
        Assert.True(vm.IsPassword && vm.HasNote);
        vm.Password = "right";
        var saving = vm.SavePasswordCommand.ExecuteAsync(null);
        Assert.Equal("", vm.Password);
        var asked = await phone.WaitForAsync("unlockEnrollRequest");
        Assert.Equal("guard", asked.Data.GetProperty("via").GetString());
        using var line = await guard.Setup.Connect("phone-1", d);
        using var finger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await line.Say(new JsonObject { ["t"] = "unlockEnroll", ["publicKey"] = Convert.ToBase64String(finger.ExportSubjectPublicKeyInfo()) }.ToJsonString());
        await saving.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.StartsWith("Done.", vm.Note);
        Assert.True(await Soon(() => pc.Core.Remote.UnlockState == "ready"));
        await vm.ForgetFingerAsync();
        Assert.False(guard.Setup.Unlock.IsReady);
        Assert.True(await Soon(() => pc.Core.Remote.UnlockState == "needsSetup"));
        d.Dispose();
    }

    [Fact]
    public void A_password_frame_is_read_whole_or_not_at_all()
    {
        using var m = new MemoryStream();
        Assert.Null(GuardTalk.ReadPassword("P"u8));
        Assert.Null(GuardTalk.ReadPassword([(byte)'P', 5, 1, 2]));
        Assert.Null(GuardTalk.ReadPassword([(byte)'P', 1, 65, 1, 66, 1]));
        var (d, c, p) = GuardTalk.ReadPassword([(byte)'P', 1, 65, 1, 66, 0xFC, 0])!.Value;
        Assert.Equal(("A", "B", "ü"), (d, c, new string(p)));
    }

    // ---------------- §23.4: what the guard does isn't a hand at the PC ----------------

    [Fact]
    public async Task A_guard_that_drives_is_no_use_of_the_PC_and_locks_no_other()
    {
        using var guard = new FakeGuard { Installed = true };
        var idle = 5;
        var space = RoamTests.FastSpace();
        space.ActivitySampler = () => new(idle < 90, idle);
        await using var pc = new TestHost(name: "Desk-PC", guard: () => guard, space: space);
        Assert.True(await Soon(() => pc.Core.Guard.Stands == GuardStands.Ready && pc.Core.SpaceEngine.OwnActivity.InUse));
        idle = 300;
        Assert.True(await Soon(() => !pc.Core.SpaceEngine.OwnActivity.InUse));
        using var d = guard.Setup.Allow("Other");
        using var line = await guard.Setup.Connect("Other", d);
        await line.Say("""{"t":"drive","on":true}""");
        Assert.True(await Soon(() => pc.Core.Guard.Drives));
        Assert.True(pc.Core.Roam.GuardDrives());
        idle = 0; // Windows counts the guard's keys like any
        await Task.Delay(600, Ct);
        Assert.False(pc.Core.SpaceEngine.OwnActivity.InUse);
    }

    // ---------------- §23.6 ----------------

    [Fact]
    public async Task A_linked_computer_sees_and_uses_this_one_and_nobody_else_does()
    {
        using var guard = new FakeGuard();
        var screens = new FakeScreenFactory();
        var control = new FakeDesktopControl();
        var (pc, mac) = await LinkedAsync(guard, control: control, remote: new() { Pipelines = () => screens, System = () => new FakeRemoteSystem(), TailscaleAddrs = () => [], OpenTimeout = TimeSpan.FromSeconds(1) });
        await using var _1 = pc; await using var _2 = mac;
        await using (var stranger = new FakeScreenClient(RoamTests.SpaceKey))
        {
            await stranger.ConnectAsync(pc.Core.Link.Port);
            await stranger.OpenFromComputerAsync("Nobody");
            Assert.True(await stranger.WaitClosedAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(4003, (int?)stranger.CloseStatus);
        }
        await using (var wrong = new FakeScreenClient(new byte[32]))
        {
            await wrong.ConnectAsync(pc.Core.Link.Port);
            await wrong.OpenFromComputerAsync("Other");
            Assert.True(await wrong.WaitClosedAsync(TimeSpan.FromSeconds(5)));
        }
        await mac.Core.Bus.SendAsync("Desk-PC", "remoteControl", new { action = "type", text = "before" }); // it isn't looking yet
        await Task.Delay(700, Ct); // and it has long arrived when it does, also on a slow machine
        await using var c = new FakeScreenClient(RoamTests.SpaceKey);
        await c.ConnectAsync(pc.Core.Link.Port);
        await c.OpenFromComputerAsync("Other");
        Assert.True(await Soon(() => screens.Made.Count == 1));
        await Task.Delay(200, Ct);
        screens.Last.Raise(new HIB.Core.Remote.ScreenPipelineEvent(HIB.Core.Remote.ScreenPipelineEventKind.SourceChanged, @"\\.\DISPLAY1", new HIB.Core.Remote.PixelBox(0, 0, 2560, 1440)));
        await c.SequenceUntilAsync(s => s.Contains("screenOpened"));
        Assert.Equal("Other", pc.Core.Remote.ViewingPhone);
        await mac.Core.Bus.SendAsync("Desk-PC", "remoteControl", new { action = "type", text = "hello" });
        Assert.True(await Soon(() => control.Log.Contains("text hello")));
        Assert.DoesNotContain("text before", control.Log);
    }

    // ---------------- §23.7 ----------------

    [Fact]
    public async Task Whoever_is_at_home_wakes_a_computer()
    {
        using var guard = new FakeGuard();
        var (pcWake, macWake) = (new FakeWakeSystem(), new FakeWakeSystem { Nets = [new("02:AA:BB:CC:DD:02", "wifi", "192.168.1.30", "255.255.255.0", true)] });
        var (pc, mac) = await LinkedAsync(guard, pcWake, macWake);
        await using var _2 = mac;
        Assert.True(await Soon(() => mac.Core.Wake.Of("Desk-PC") is not null && pc.Core.Wake.Of("Other") is not null));
        Assert.False(mac.Core.Wake.CanAsk("Desk-PC")); // it's awake
        Assert.Equal(WakeResult.Awake, await mac.Core.Wake.WakeAsync("Desk-PC"));
        Assert.Empty(macWake.Sent);

        // A phone far away asks this computer.
        await using var phone = new FakePhone(mac.Core.BuildQr()) { Name = "Phone" };
        await phone.ConnectAsync();
        await phone.SendDeviceAsync();
        await phone.WaitForAsync("wakeInfo");
        await pc.DisposeAsync();
        Assert.True(await Soon(() => !mac.Core.Bus.Has("Desk-PC")));
        await phone.SendAsync("wakeDevice", new { id = "Desk-PC" });
        var sent = await phone.WaitForAsync("wakeSent");
        Assert.True(sent.Data.GetProperty("ok").GetBoolean());
        Assert.Equal(3, macWake.Sent.Count);
        var (packet, to) = macWake.Sent.First();
        Assert.Equal(102, packet.Length);
        Assert.Equal("255.255.255.255 192.168.1.255 192.168.1.20", to);
        Assert.Equal(new byte[] { 0x02, 0xAA, 0xBB, 0xCC, 0xDD, 0x01 }, packet[96..]);

        // It never answers: what to look at is said, and its address isn't written down anywhere.
        Assert.True(mac.Core.Wake.CanAsk("Desk-PC"));
        await Task.Delay(150, Ct);
        var r = await mac.Core.Wake.WakeAsync("Desk-PC");
        Assert.Equal(WakeResult.NoAnswer, r);
        Assert.Contains("BIOS", mac.Core.Wake.Says("Desk-PC", "Desk-PC", r));
        Assert.DoesNotContain(mac.Core.LogLines, l => l.Contains("AA:BB") || l.Contains("192.168.1.20"));
        Assert.Contains("doesn't know", mac.Core.Wake.Says("x", "x", WakeResult.Unknown));
    }

    [Fact]
    public async Task The_test_only_sleeps_when_somebody_will_call()
    {
        using var guard = new FakeGuard();
        var pcWake = new FakeWakeSystem();
        var (pc, mac) = await LinkedAsync(guard, pcWake, new FakeWakeSystem());
        await using var _1 = pc; await using var _2 = mac;
        Assert.True(await Soon(() => mac.Core.Wake.Of("Desk-PC") is not null));
        Assert.StartsWith("It works", await pc.Core.Wake.TestAsync());
        pcWake.Slept = TimeSpan.FromSeconds(151);
        Assert.Contains("didn't wake it", await pc.Core.Wake.TestAsync());
        await mac.DisposeAsync();
        Assert.True(await Soon(() => !pc.Core.Bus.Has("Other")));
        pcWake.Slept = null;
        Assert.StartsWith("None of your devices", await pc.Core.Wake.TestAsync());
    }

    [Fact]
    public void Wake_information_is_read_carefully()
    {
        static WakeInfo? P(string json) { using var d = JsonDocument.Parse(json); return WakeInfo.Parse(d.RootElement); }
        Assert.Null(P("""{"nets":[]}"""));
        var i = P("""{"id":"PC","nets":[{"mac":"aa-bb-cc-dd-ee-02","kind":"x","ip":"8.8.8.8","mask":"zz","up":true},{"mac":"FF:FF:FF:FF:FF:FF"},{"mac":"00:00:00:00:00:00"},7],"can":"perhaps","why":"<b>"}""")!;
        Assert.Equal(("unknown", ""), (i.Can, i.Why));
        var n = Assert.Single(i.Nets);
        Assert.Equal(("AA:BB:CC:DD:EE:02", "cable", ""), (n.Mac, n.Kind, n.Mask));
        // A stranger's address gets nothing: only everybody on the own network.
        Assert.Equal("255.255.255.255", string.Join(" ", WakePacket.Targets(n)));
    }
}
