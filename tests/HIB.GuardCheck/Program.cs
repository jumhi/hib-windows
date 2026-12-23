// Tries H.I.B Guard on a real Windows, as one step after the other. For a throw-away machine only: it installs the guard, locks the
// session, types the password it was given and removes everything again.
//   try <HIB.exe> <folder for pictures>   (administrator; HIB_CHECK_PASSWORD = the signed-in user's password)
//   deny                                  (a normal user: everything must be refused)
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using HIB.Core.Guard;
using HIB.Core.Guard.Windows;

var failed = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok    " : "  WRONG ") + what); if (!ok) failed++; }

switch (args.FirstOrDefault())
{
    case "deny": Deny(); break;
    case "try": await TryAsync(args[1], args[2]); break;
    case "remove": GuardSetup.Remove(); break;
    default: Console.WriteLine("try <HIB.exe> <pictures> | deny | remove"); return 2;
}
Console.WriteLine(failed == 0 ? "Everything as it should be." : $"{failed} wrong.");
return failed == 0 ? 0 : 1;

void Deny()
{
    Console.WriteLine($"As {Environment.UserName}, a normal user:");
    Check(!GuardSetup.IsAdmin, "not an administrator");
    bool Refused(Action a) { try { a(); return false; } catch (Exception e) when (e is UnauthorizedAccessException or IOException or Win32Exception or GuardSetupException) { return true; } }
    Check(GuardPipes.Call(GuardPipes.Admin) is null, "the pipe of the elevated window doesn't open");
    using (var open = GuardPipes.Call(GuardPipes.Open))
    {
        Check(open is not null, "the open pipe opens");
        if (open is not null)
        {
            var first = GuardTalk.HearAsync(open).WaitAsync(TimeSpan.FromSeconds(5)).Result;
            Check(first is not null && GuardStatus.Read(first) is not null, "and tells the state");
        }
    }
    Check(Refused(() => Directory.GetFiles(GuardPlaces.Keys)), "the keys can't be listed");
    Check(Refused(() => File.ReadAllBytes(Path.Combine(GuardPlaces.Keys, "key.dpapi"))), "the key can't be read");
    Check(Refused(() => File.WriteAllText(Path.Combine(GuardPlaces.Folder, "x.dll"), "x")), "nothing can be put into the guard's folder");
    Check(Refused(() => File.WriteAllText(Path.Combine(GuardPlaces.Libraries, "x.dll"), "x")), "nor among its libraries");
    Check(Refused(() => { using var f = new FileStream(GuardPlaces.Exe, FileMode.Open, FileAccess.Write); }), "its program can't be changed");
    Check(ReadLog().Length > 0, "its log can be read (meant so: it holds names of devices, no keys and no text)");
    var opened = 0;
    foreach (var p in Process.GetProcessesByName("HIB-Guard"))
    {
        var h = Native.OpenProcess(0x10 | 0x20 | 0x8 | 0x40 /* read, write, change memory, take handles */, false, (uint)p.Id);
        if (h != 0) { opened++; Native.CloseHandle(h); }
    }
    Check(Process.GetProcessesByName("HIB-Guard").Length == 2 && opened == 0, "neither of its two processes can be opened");
    Check(Refused(() => GuardSetup.Install(Environment.ProcessPath!)) && Refused(GuardSetup.Remove), "it can't be set up or removed");
}

async Task TryAsync(string exe, string shots)
{
    Directory.CreateDirectory(shots);
    Console.WriteLine("Setting it up");
    Check(!ManagedPc.Now(), "this PC isn't managed");
    GuardSetup.Install(Path.GetFullPath(exe), s => Console.WriteLine("  " + s));
    Check(GuardSetup.IsInstalled && GuardSetup.IsRunning, "the service runs");
    foreach (var p in new[] { GuardPlaces.Folder, GuardPlaces.Keys, GuardPlaces.Exe }) Console.WriteLine(Run("icacls.exe", p).Trim());
    Console.WriteLine(Run("sc.exe", "qc", GuardPlaces.Service).Trim());
    Console.WriteLine(Run("netsh.exe", "advfirewall", "firewall", "show", "rule", "name=" + GuardPlaces.RuleName).Trim());

    Console.WriteLine("Allowing a device");
    using var d = GuardCrypto.NewKey();
    using var admin = GuardPipes.Call(GuardPipes.Admin) ?? throw new Exception("the administrator's pipe doesn't open");
    var commit = await GuardTalk.AskAsync(admin, new() { ["t"] = "offer", ["device"] = "check" });
    var shown = await GuardTalk.AskAsync(admin, new() { ["t"] = "key", ["device"] = "check", ["name"] = "Test phone", ["key"] = Convert.ToBase64String(GuardCrypto.Point(d)) });
    byte[] B(JsonObject? o, string n) => Convert.FromBase64String(o![n]!.GetValue<string>());
    var g = B(shown, "key");
    Check(GuardCrypto.Kept(B(commit, "commit"), g, B(shown, "r")), "the promise is kept");
    Check(shown!["digits"]!.GetValue<string>() == GuardCrypto.Digits(g, GuardCrypto.Point(d), B(shown, "r")), "both sides have the same digits");
    Check((await GuardTalk.AskAsync(admin, new() { ["t"] = "allow", ["device"] = "check" }))!["ok"]!.GetValue<bool>(), "allowed");

    Console.WriteLine("On the line");
    using (var bad = GuardCrypto.NewKey())
    {
        var refused = false;
        try { (await Device.Connect(bad, g)).Dispose(); } catch (IOException) { refused = true; }
        Check(refused, "another key is refused");
    }
    using var phone = await Device.Connect(d, g);
    Console.WriteLine("  " + phone.State);
    Check(phone.Desk == "user", "the desk is the user's");
    var main = phone.State!["screens"]!.AsArray().First(s => s!["main"]!.GetValue<bool>())!;
    var (w, h) = (main["w"]!.GetValue<double>(), main["h"]!.GetValue<double>());
    await phone.Say("""{"t":"drive","on":true}""");
    Check(await Until(() => phone.State!["drive"]!.GetValue<string>() == "on"), "it drives");
    await phone.Say($$"""{"t":"move","x":{{(int)(w / 2)}},"y":{{(int)(h / 2)}}}""");
    Check(await Until(() => Native.GetCursorPos(out var p) && Math.Abs(p.X - w / 2) < 3 && Math.Abs(p.Y - h / 2) < 3), "the mouse goes to the middle");
    Check(await Until(() => Native.FindWindowW("HIB.GuardPill", null) != 0), "the pill is there");
    Shot(Path.Combine(shots, "guard-pill.png"));

    var typed = Path.Combine(Path.GetTempPath(), "hib-typed.txt");
    File.Delete(typed);
    using (var box = Process.Start(new ProcessStartInfo("powershell.exe") { ArgumentList = { "-NoProfile", "-Command", """
        Add-Type -AssemblyName System.Windows.Forms
        $f = [System.Windows.Forms.Form]@{ Text='H.I.B check'; TopMost=$true; StartPosition='CenterScreen' }
        $t = [System.Windows.Forms.TextBox]@{ Multiline=$true; AcceptsTab=$true; Dock='Fill' }
        $t.Add_TextChanged({ [IO.File]::WriteAllText($args0, $t.Text, (New-Object Text.UTF8Encoding $false, $false)) }.GetNewClosure())
        $f.Controls.Add($t); $f.Add_Shown({ $f.Activate(); $t.Focus() }); [System.Windows.Forms.Application]::Run($f)
        """.Replace("$args0", "'" + typed + "'") }, UseShellExecute = false })!)
    {
        await Until(() => Native.FindWindowW(null, "H.I.B check") != 0, 20);
        await Task.Delay(1500);
        await phone.Say("""{"t":"button","b":"left","down":true}""");
        await phone.Say("""{"t":"button","b":"left","down":false}""");
        await phone.Say("""{"t":"text","s":"Grüße مرحبا 👋 "}""");
        foreach (var down in new[] { "true", "false" }) await phone.Say($$"""{"t":"key","usage":4,"down":{{down}}}""");
        string Text() { try { return File.ReadAllText(typed); } catch (IOException) { return ""; } }
        Check(await Until(() => Text() == "Grüße مرحبا 👋 a"), $"what was typed arrived: '{Text()}'");
        Shot(Path.Combine(shots, "guard-typed.png"));
        Console.WriteLine("  admin in front: " + phone.State!["admin"]);
        box.Kill(true);
    }

    if (Environment.GetEnvironmentVariable("HIB_CHECK_PASSWORD") is { Length: > 0 } password)
    {
        Console.WriteLine("At the lock screen");
        var right = Native.LogonUserW(Environment.UserName, ".", password, 3, 0, out var token);
        if (right) Native.CloseHandle(token);
        Check(right, "the password is really this user's");
        Check(Native.LockWorkStation(), "Windows takes the lock");
        if (await Until(() => phone.Desk == "lock", 20))
        {
            Check(true, "the desk is the lock screen");
            Console.WriteLine("  " + phone.State);
            await phone.Say("""{"t":"see","on":true,"maxW":1280}""");
            Check(await Until(() => phone.Pictures.Count > 0, 10), "a picture of it comes");
            await Task.Delay(1500);
            phone.Keep(Path.Combine(shots, "guard-lock.jpg"));
            if (phone.State!["cad"]!.GetValue<bool>())
            {
                var before = phone.Newest();
                await phone.Say("""{"t":"cad"}""");
                var lifted = await Until(() => !phone.Newest().AsSpan().SequenceEqual(before), 6);
                await Task.Delay(1500);
                phone.Keep(Path.Combine(shots, "guard-cad.jpg"));
                Check(lifted, "Ctrl+Alt+Del over the line changes the lock screen");
                if (!lifted)
                {
                    // Not possible on this machine: said above. The typing is still worth a try without it.
                    Console.WriteLine("  switching Ctrl+Alt+Del off on this machine for the rest");
                    Microsoft.Win32.Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "DisableCAD", 1);
                    await Until(() => !phone.State!["cad"]!.GetValue<bool>());
                }
            }
            await phone.Say("""{"t":"wakeScreen"}""");
            await Task.Delay(3000);
            phone.Keep(Path.Combine(shots, "guard-curtain-up.jpg"));
            await phone.Say(new JsonObject { ["t"] = "text", ["s"] = password }.ToJsonString());
            await Task.Delay(700);
            phone.Keep(Path.Combine(shots, "guard-password.jpg"));
            foreach (var down in new[] { "true", "false" }) await phone.Say($$"""{"t":"key","usage":40,"down":{{down}}}""");
            Check(await Until(() => phone.Desk == "user", 25), "the password typed over the line unlocks it");
            phone.Keep(Path.Combine(shots, "guard-after.jpg"));
            var seen = phone.Pictures.Count;
            await Task.Delay(1500);
            Check(phone.Pictures.Count == seen, "no picture of the user's own desktop");
        }
        else { Check(false, "the desk never was the lock screen: " + phone.State); Shot(Path.Combine(shots, "guard-no-lock.png")); }

        Console.WriteLine("With the phone's finger");
        using var finger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Check((await GuardTalk.AskPasswordAsync(admin, "check", "This PC", "wrong".ToCharArray()))!["ok"]!.GetValue<bool>() == false, "a wrong password is refused");
        Check((await GuardTalk.AskPasswordAsync(admin, "check", "This PC", password.ToCharArray()))!["ok"]!.GetValue<bool>(), "the right one is taken");
        await phone.Say(new JsonObject { ["t"] = "unlockEnroll", ["publicKey"] = Convert.ToBase64String(finger.ExportSubjectPublicKeyInfo()) }.ToJsonString());
        Check(await Until(() => phone.Said("unlockEnrollResult")?["ok"]?.GetValue<bool>() == true), "the phone's key is taken");
        Check(Native.LockWorkStation() && await Until(() => phone.Desk == "lock", 20), "locked again");
        await Task.Delay(2000);
        await phone.Say("{\"t\":\"unlockRequest\"}");
        Check(await Until(() => phone.Said("unlockChallenge") is not null), "the guard asks for the finger");
        var nonce = phone.Said("unlockChallenge")?["nonce"]?.GetValue<string>() ?? "";
        var sig = finger.SignData(Encoding.UTF8.GetBytes("hib-unlock-v1|This PC|" + nonce), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        await phone.Say(new JsonObject { ["t"] = "unlockApprove", ["nonce"] = nonce, ["sig"] = Convert.ToBase64String(sig) }.ToJsonString());
        Check(await Until(() => phone.Said("unlockResult") is not null, 25) && phone.Said("unlockResult")!["ok"]!.GetValue<bool>(), "the finger unlocks it: " + phone.Said("unlockResult")?.ToJsonString());
        phone.Keep(Path.Combine(shots, "guard-finger.jpg"));
        await phone.Say("{\"t\":\"drive\",\"on\":true}");
        await Until(() => phone.State!["drive"]!.GetValue<string>() == "on");
    }

    Console.WriteLine("Stop");
    using (var open = GuardPipes.Call(GuardPipes.Open)!)
    {
        await GuardTalk.HearAsync(open);
        await GuardTalk.SayAsync(open, new() { ["t"] = "stop" });
        Check(await Until(() => phone.State!["drive"]!.GetValue<string>() == "stopped"), "Stop ends it");
    }
    Check(await Until(() => Native.FindWindowW("HIB.GuardPill", null) == 0), "the pill goes");
    var log = ReadLog();
    Console.WriteLine(log);
    Check(!log.Contains("Gr") && !log.Contains(Environment.GetEnvironmentVariable("HIB_CHECK_PASSWORD") ?? "\0"), "nothing typed is in the log");
}

static string ReadLog() { using var f = new StreamReader(new FileStream(GuardPlaces.Log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)); return f.ReadToEnd(); }

static string Run(string tool, params string[] words)
{
    var s = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, tool)) { UseShellExecute = false, RedirectStandardOutput = true };
    foreach (var x in words) s.ArgumentList.Add(x);
    using var p = Process.Start(s)!;
    var text = p.StandardOutput.ReadToEnd();
    p.WaitForExit();
    return text;
}

static async Task<bool> Until(Func<bool> when, int seconds = 8)
{
    for (var i = 0; i < seconds * 20; i++) { if (when()) return true; await Task.Delay(50); }
    return false;
}

static void Shot(string file)
{
    var s = new ProcessStartInfo("pwsh.exe") { UseShellExecute = false };
    foreach (var a in new[] { "-NoProfile", "-File", Path.Combine(Environment.GetEnvironmentVariable("HIB_CHECK_SCRIPTS") ?? ".", "shot.ps1"), file }) s.ArgumentList.Add(a);
    try { using var p = Process.Start(s)!; p.WaitForExit(30000); } catch (Win32Exception) { }
}

sealed class Device : IDisposable
{
    readonly GuardLine _line;
    public readonly ConcurrentQueue<byte[]> Pictures = new();
    public JsonObject? State { get; private set; }
    readonly ConcurrentDictionary<string, JsonObject> _said = new();
    public JsonObject? Said(string t) => _said.GetValueOrDefault(t);
    public string Desk => State?["desk"]?.GetValue<string>() ?? "";

    Device(GuardLine line, byte[] first)
    {
        _line = line;
        Take(first);
        _ = Task.Run(async () => { try { while (await line.ReceiveAsync() is { } f) Take(f); Console.WriteLine("  the line closed"); } catch (Exception e) { Console.WriteLine("  the line ended: " + e.Message); } });
        _ = Task.Run(async () => { try { for (var n = 1; ; n++) { await Task.Delay(5000); await Say($$"""{"t":"ping","n":{{n}}}"""); } } catch { } });
    }

    void Take(byte[] f)
    {
        if (f[0] == GuardPicture.Mark) Pictures.Enqueue(f);
        else if (JsonNode.Parse(f) is JsonObject o && o["t"]?.GetValue<string>() == "state") State = o;
        else if (JsonNode.Parse(f) is JsonObject other && other["t"]?.GetValue<string>() is { } t) _said[t] = other;
    }

    public static async Task<Device> Connect(ECDiffieHellman d, byte[] g)
    {
        var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync("127.0.0.1", GuardServerOptions.DefaultPort);
        using var soon = new CancellationTokenSource(10000);
        var (line, first) = await GuardLine.OpenAsync(tcp.GetStream(), "check", "Test phone", d, g, soon.Token);
        return new(line, first);
    }

    public byte[] Newest() => Pictures.LastOrDefault() is { } f && GuardPicture.Read(f) is { } p ? p.Jpeg : [];
    public Task Say(string json) => _line.SendAsync(Encoding.UTF8.GetBytes(json));
    public void Keep(string file) { if (Pictures.LastOrDefault() is { } f && GuardPicture.Read(f) is { } p) { File.WriteAllBytes(file, p.Jpeg); Console.WriteLine($"  picture {p.Seq}: {p.W}×{p.H}, cursor {p.X:0.00} {p.Y:0.00}, {p.Jpeg.Length / 1024} KB"); } }
    public void Dispose() => _line.Dispose();
}

static partial class Native
{
    public struct POINT { public int X, Y; }
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetCursorPos(out POINT p);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] public static partial nint FindWindowW(string? cls, string? title);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool LockWorkStation();
    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool LogonUserW(string user, string domain, string password, int kind, int provider, out nint token);
    [LibraryImport("kernel32.dll", SetLastError = true)] public static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool CloseHandle(nint h);
}
