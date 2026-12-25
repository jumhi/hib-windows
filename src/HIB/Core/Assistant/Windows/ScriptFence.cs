// The fence around a script the assistant runs on this PC (docs/SPACE.md §37.1). It is an app container, the same wall Windows puts around apps
// from its Store: no internet and no other computer, no keys, no registry of the user, no data of other programs; files only in the folders it
// was given. A job holds everything it starts: it ends together, after a minute, on Stop, and when H.I.B ends. No administrator is needed.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace HIB.Core.Assistant;

/// <param name="Exit">0: it went well.</param>
public sealed record ScriptEnd(int Exit, string Text, bool Late = false);

public interface IScriptFence
{
    /// <summary>The program for this language, or null.</summary>
    string? Program(string language);
    /// <summary>Runs it; <paramref name="folders"/> (name → path) are all it may read and change. Cancelled: it is ended.</summary>
    Task<ScriptEnd> RunAsync(string language, string code, string input, IReadOnlyDictionary<string, string> folders, CancellationToken ct);
}

[SupportedOSPlatform("windows")]
public sealed unsafe partial class ScriptFence : IScriptFence
{
    const string Name = "HIB.Assistant.Scripts";
    const int Most = 200_000;
    public TimeSpan Limit { get; init; } = TimeSpan.FromSeconds(60);
    readonly Lock _gate = new();

    static string Env(string name) => Environment.GetEnvironmentVariable(name) ?? "";
    static string Windows => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    public string? Program(string language)
    {
        static string? Newest(string root, string pattern, string file)
        {
            try { return !Directory.Exists(root) ? null : Directory.GetDirectories(root, pattern).OrderByDescending(d => d.Length).ThenByDescending(d => d, StringComparer.Ordinal).Select(d => Path.Combine(d, file)).FirstOrDefault(File.Exists); }
            catch { return null; }
        }
        string files = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), own = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
        return language switch
        {
            "powershell" => Path.Combine(Windows, @"System32\WindowsPowerShell\v1.0\powershell.exe"),
            "python" => Newest(files, "Python3*", "python.exe") ?? Newest(Path.Combine(own, "Python"), "Python3*", "python.exe"),
            "javascript" => new[] { files, own }.Select(d => Path.Combine(d, "nodejs", "node.exe")).FirstOrDefault(File.Exists),
            _ => null,
        };
    }

    /// <summary>
    /// Behind the fence PowerShell doesn't find its own commands by itself, only when told where they are. And before Move-, Rename- and Remove-Item,
    /// Set- and Push-Location touch C:\Users\…, they look through every folder from the drive's root down for how each name is written, which the wall
    /// refuses. A path that names its provider is taken as it is, so the first three get theirs that way. The other two go to a drive that begins at one
    /// of the user's folders (Downloads:\), where nothing above is looked at. Everything else about the five stays Windows' own.
    /// </summary>
    const string Before = """
        foreach ($m in 'Utility','Management','Security','Archive') { try { Import-Module ('Microsoft.PowerShell.' + $m) } catch { } }
        function global:Get-FencePath($p) {
            $s = [string]$p
            if ($s.Contains('::')) { return $p }
            if ($s -match '^\\\\|^[A-Za-z]:[\\/]') { }
            elseif ($s -match '^~(?=$|[\\/])') { $s = $env:USERPROFILE + $s.Substring(1) }
            elseif ($s -eq '' -or $s -match '^[^\\/]*:') { return $p }
            elseif ((Get-Location).Provider.Name -ne 'FileSystem') { return $p }
            else { $s = (Get-Location).ProviderPath.TrimEnd('\') + '\' + ($s -replace '^(\.[\\/])+', '') }
            $all = New-Object Collections.Generic.List[string]
            foreach ($one in ($s.Replace('/', '\') -split '\\')) { if ($one -eq '..' -and $all.Count -gt 1) { $all.RemoveAt($all.Count - 1) } elseif ($one -ne '.') { $all.Add($one) } }
            'Microsoft.PowerShell.Core\FileSystem::' + ($all -join '\')
        }
        function global:Get-FencePlace($p) {
            $full = ([string](Get-FencePath $p)) -replace '^.*::', ''
            foreach ($d in Get-PSDrive -PSProvider FileSystem) { if ($d.Description -eq 'fence' -and ($full + '\').StartsWith($d.Root.TrimEnd('\') + '\', 'OrdinalIgnoreCase')) { return $d.Name + ':\' + $full.Substring($d.Root.TrimEnd('\').Length).TrimStart('\') } }
            $p
        }
        (Get-PSProvider FileSystem).Home = $env:USERPROFILE
        foreach ($n in $env:HIB_FOLDERS -split ';') { try { New-PSDrive -Name $n -PSProvider FileSystem -Root (Get-Item ('env:' + $n)).Value -Description fence -Scope Global | Out-Null } catch { } }
        foreach ($n in 'Move-Item','Rename-Item','Remove-Item','Set-Location','Push-Location') {
            $m = New-Object Management.Automation.CommandMetadata (Get-Command $n -CommandType Cmdlet)
            $how = if ($n -like '*Location') { 'Get-FencePlace' } else { 'Get-FencePath' }
            Set-Item ('function:global:' + $n) ([scriptblock]::Create([Management.Automation.ProxyCommand]::GetCmdletBindingAttribute($m) + ' param(' + [Management.Automation.ProxyCommand]::GetParamBlock($m) + ') process {
                $h = @{}
                foreach ($k in $PSBoundParameters.Keys) {
                    $v = $PSBoundParameters[$k]
                    $h[$k] = if ($k -notin ''Path'',''LiteralPath'',''Destination'') { $v } elseif ($v -is [array]) { ,@($v | ForEach-Object { ' + $how + ' $_ }) } else { ' + $how + ' $v }
                }
                & Microsoft.PowerShell.Management\' + $n + ' @h }'))
        }
        """;

    public Task<ScriptEnd> RunAsync(string language, string code, string input, IReadOnlyDictionary<string, string> folders, CancellationToken ct) => Task.Run(() => Run(language, code, input, folders, ct), ct);

    /// <summary>Any line of the plain command line behind the same wall, to try the wall itself: that program needs no desktop, PowerShell does.</summary>
    internal ScriptEnd Try(string line, IReadOnlyDictionary<string, string> folders, CancellationToken ct = default) => Run("", "", "", folders, ct, line);

    ScriptEnd Run(string language, string code, string input, IReadOnlyDictionary<string, string> folders, CancellationToken ct, string? plain = null)
    {
        var program = plain is not null ? Path.Combine(Windows, @"System32\cmd.exe") : Program(language) ?? throw new FileNotFoundException();
        nint sid = 0;
        if (CreateAppContainerProfile(Name, "H.I.B scripts", "Scripts the assistant runs", 0, 0, out sid) != 0 && DeriveAppContainerSidFromAppContainerName(Name, out sid) is var bad and not 0) throw new Win32Exception(bad);
        string? temp = null;
        List<string> fresh = [];
        try
        {
            var who = new SecurityIdentifier(sid);
            Marshal.ThrowExceptionForHR(GetAppContainerFolderPath(who.Value, out var home));
            temp = Path.Combine(home, "Temp", Guid.NewGuid().ToString("N")[..12]);
            Directory.CreateDirectory(temp);
            lock (_gate)
            {
                foreach (var f in folders.Values.Distinct(StringComparer.OrdinalIgnoreCase)) Open(f, who, FileSystemRights.Modify);
                if (program.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase)) Open(Path.GetDirectoryName(program)!, who, FileSystemRights.ReadAndExecute);
            }
            ct.ThrowIfCancellationRequested();
            // What PowerShell runs by itself whenever it starts lies in Documents. It stays as it was: nothing gets out of the fence that way.
            var started = folders.TryGetValue("Documents", out var docs) ? new[] { "WindowsPowerShell", "PowerShell" }.Select(n => Path.Combine(docs, n)).ToList() : [];
            foreach (var s in started.Where(Directory.Exists)) Keep(s, who);
            fresh = started.Where(s => !Path.Exists(s)).ToList();

            var file = Path.Combine(temp, "script" + language switch { "powershell" => ".txt", "python" => ".py", _ => ".js" });
            File.WriteAllText(file, code, new UTF8Encoding(false));
            var before = Path.Combine(temp, "before.txt");
            if (language == "powershell") File.WriteAllText(before, Before, new UTF8Encoding(false));
            var env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                // Nothing of H.I.B's own surroundings goes in: they may hold keys.
                ["SystemRoot"] = Windows, ["windir"] = Windows, ["SystemDrive"] = Path.GetPathRoot(Windows)!.TrimEnd('\\'), ["ComSpec"] = Path.Combine(Windows, @"System32\cmd.exe"), ["PATHEXT"] = ".COM;.EXE;.BAT;.CMD",
                ["PATH"] = string.Join(';', Path.Combine(Windows, "System32"), Windows, Path.Combine(Windows, @"System32\WindowsPowerShell\v1.0"), Path.GetDirectoryName(program)),
                ["PSModulePath"] = Path.Combine(Windows, @"System32\WindowsPowerShell\v1.0\Modules"), ["ProgramFiles"] = Env("ProgramFiles"), ["ProgramData"] = Env("ProgramData"),
                ["PROCESSOR_ARCHITECTURE"] = Env("PROCESSOR_ARCHITECTURE"), ["NUMBER_OF_PROCESSORS"] = Env("NUMBER_OF_PROCESSORS"),
                ["USERPROFILE"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ["USERNAME"] = Environment.UserName, ["TEMP"] = temp, ["TMP"] = temp, ["LOCALAPPDATA"] = home, ["APPDATA"] = home, ["HIB_INPUT"] = input,
                ["PYTHONUTF8"] = "1", ["PYTHONDONTWRITEBYTECODE"] = "1",
            };
            foreach (var (k, v) in folders) env[k.ToUpperInvariant()] = v;
            env["HIB_FOLDERS"] = string.Join(';', folders.Keys);
            // $HOME is made of these two.
            var user = env["USERPROFILE"];
            if (Path.GetPathRoot(user) is [_, ':', ..]) (env["HOMEDRIVE"], env["HOMEPATH"]) = (user[..2], user[2..]);
            var given = input.Length == 0 ? "" : " " + Quoted(input);
            var line = plain is not null ? $"\"{program}\" /d /s /c \"{plain}\"" : language switch
            {
                // Read and started as words, so nothing about which files may run has to be changed.
                "powershell" => $"\"{program}\" -NoLogo -NoProfile -NonInteractive -OutputFormat Text -Command \"[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); $ProgressPreference='SilentlyContinue'; $ErrorActionPreference='Stop'; "
                                + $". ([scriptblock]::Create([IO.File]::ReadAllText('{before.Replace("'", "''")}'))); "
                                + $"try {{ & ([scriptblock]::Create([IO.File]::ReadAllText('{file.Replace("'", "''")}'))) {(input.Length == 0 ? "" : "$env:HIB_INPUT")} | Out-String -Width 200 | Write-Output }} catch {{ [Console]::Out.WriteLine(($_ | Out-String)); exit 1 }}\"",
                "python" => $"\"{program}\" -I -X utf8 \"{file}\"{given}",
                // Without these Node looks at every folder above the script first, and those are shut.
                _ => $"\"{program}\" --preserve-symlinks --preserve-symlinks-main \"{file}\"{given}",
            };
            return Start(sid, line, temp, string.Concat(env.Select(e => $"{e.Key}={e.Value}\0")) + "\0", ct);
        }
        finally
        {
            FreeSid(sid);
            foreach (var s in fresh) try { if (Directory.Exists(s)) Directory.Delete(s, true); else File.Delete(s); } catch { }
            try { if (temp is not null) Directory.Delete(temp, true); } catch { }
        }
    }

    /// <summary>One argument as Windows programs take them apart.</summary>
    internal static string Quoted(string s)
    {
        var b = new StringBuilder("\"");
        var slashes = 0;
        foreach (var c in s.Replace('\0', ' '))
        {
            if (c == '\\') { slashes++; continue; }
            b.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
            slashes = 0;
        }
        return b.Append('\\', slashes * 2).Append('"').ToString();
    }

    /// <summary>Lets the container into a folder, once: the folder keeps it, and only scripts behind this fence are this somebody.</summary>
    static void Open(string folder, SecurityIdentifier who, FileSystemRights rights)
    {
        if (!Directory.Exists(folder)) return;
        var d = new DirectoryInfo(folder);
        var now = d.GetAccessControl(AccessControlSections.Access);
        if (now.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Any(r => r.IdentityReference.Equals(who) && r.AccessControlType == AccessControlType.Allow && (r.FileSystemRights & rights) == rights)) return;
        now.AddAccessRule(new FileSystemAccessRule(who, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        d.SetAccessControl(now);
    }

    /// <summary>Scripts may read it, not change it. Windows doesn't look at a "deny" for the container, so the folder no longer takes what the one
    /// above it says about it; what it says about everybody else stays word for word.</summary>
    static void Keep(string folder, SecurityIdentifier who)
    {
        const int read = (int)(FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize);
        var d = new DirectoryInfo(folder);
        var now = new RawSecurityDescriptor(d.GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorBinaryForm(), 0);
        if (now.DiscretionaryAcl is not { } old) throw new UnauthorizedAccessException(folder); // everybody may do everything there: no wall can stand on that
        var all = old.Cast<GenericAce>().ToList();
        bool Mine(GenericAce a) => a is KnownAce k && k.SecurityIdentifier.Equals(who);
        if ((now.ControlFlags & ControlFlags.DiscretionaryAclProtected) != 0 && all.Where(Mine).All(a => ((KnownAce)a).AccessMask == read)) return;
        var acl = new RawAcl(old.Revision, all.Count + 1);
        foreach (var a in all.Where(a => !Mine(a)).OrderBy(a => a.AceType is AceType.AccessDenied or AceType.AccessDeniedObject or AceType.AccessDeniedCallback ? 0 : 1))
        {
            a.AceFlags &= ~AceFlags.Inherited;
            acl.InsertAce(acl.Count, a);
        }
        acl.InsertAce(acl.Count, new CommonAce(AceFlags.ContainerInherit | AceFlags.ObjectInherit, AceQualifier.AccessAllowed, read, who, false, null));
        now.DiscretionaryAcl = acl;
        now.SetFlags(now.ControlFlags | ControlFlags.DiscretionaryAclProtected);
        var bytes = new byte[now.BinaryLength];
        now.GetBinaryForm(bytes, 0);
        var next = new DirectorySecurity();
        next.SetSecurityDescriptorBinaryForm(bytes, AccessControlSections.Access);
        d.SetAccessControl(next);
    }

    ScriptEnd Start(nint sid, string line, string at, string env, CancellationToken ct)
    {
        using var pipe = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        var job = CreateJobObjectW(0, 0);
        if (job == 0) throw new Win32Exception();
        nint list = 0, process = 0;
        try
        {
            var limits = new JobLimits { Flags = 0x2000 | 0x8 | 0x200 | 0x400, Processes = 24, JobMemory = 1_500_000_000 }; // ends with its handle; so many at once; so much memory
            if (!SetInformationJobObject(job, 9, &limits, sizeof(JobLimits))) throw new Win32Exception();
            uint ui = 0xFF; // no clipboard, no windows of others, no signing out
            SetInformationJobObject(job, 4, &ui, sizeof(uint));

            var caps = new Capabilities { Sid = sid };
            var output = pipe.ClientSafePipeHandle.DangerousGetHandle();
            nint size = 0;
            InitializeProcThreadAttributeList(0, 3, 0, ref size);
            list = Marshal.AllocHGlobal(size);
            if (!InitializeProcThreadAttributeList(list, 3, 0, ref size)) throw new Win32Exception();
            if (!UpdateProcThreadAttribute(list, 0, 0x20009, &caps, sizeof(Capabilities), 0, 0) || !UpdateProcThreadAttribute(list, 0, 0x20002, &output, sizeof(nint), 0, 0) || !UpdateProcThreadAttribute(list, 0, 0x2000D, &job, sizeof(nint), 0, 0)) throw new Win32Exception();
            var start = new StartInfo { Size = sizeof(StartInfo), Flags = 0x100, Out = output, Err = output, List = list };
            ProcessInfo p;
            fixed (char* e = env)
            {
                if (!Go(line, e, at, &start, &p))
                {
                    // Some places already hold H.I.B in a job of their own, and one with these last limits can't stand inside it.
                    var why = Marshal.GetLastPInvokeError();
                    ui = 0;
                    SetInformationJobObject(job, 4, &ui, sizeof(uint));
                    if (!Go(line, e, at, &start, &p)) throw new Win32Exception(why);
                }
            }
            process = p.Process;
            CloseHandle(p.Thread);
            pipe.DisposeLocalCopyOfClientHandle();

            var text = new StringBuilder();
            var reading = Task.Run(() =>
            {
                using var r = new StreamReader(pipe, new UTF8Encoding(false));
                var some = new char[4096];
                try { for (int n; (n = r.Read(some, 0, some.Length)) > 0;) lock (text) if (text.Length < Most) text.Append(some, 0, n); } catch (Exception e) when (e is IOException or ObjectDisposedException) { }
            });
            var late = false;
            var held = job; // the one below may be used where a pointer to it can't
            using (ct.Register(() => TerminateJobObject(held, 1)))
            {
                if (WaitForSingleObject(process, (uint)Limit.TotalMilliseconds) != 0) { late = true; TerminateJobObject(job, 1); WaitForSingleObject(process, 5000); }
                // What it left running ends with it.
                GetExitCodeProcess(process, out var exit);
                TerminateJobObject(job, 1);
                reading.Wait(TimeSpan.FromSeconds(3));
                ct.ThrowIfCancellationRequested();
                lock (text) return new((int)exit, text.ToString().Trim(), late);
            }
        }
        finally
        {
            if (process != 0) CloseHandle(process);
            CloseHandle(job);
            if (list != 0) { DeleteProcThreadAttributeList(list); Marshal.FreeHGlobal(list); }
        }
    }

    /// <summary>Its own pages of memory, no window, the surroundings given, and the wall and the job from <paramref name="start"/>. It may write into the line, so it gets a copy.</summary>
    static bool Go(string line, char* env, string at, StartInfo* start, ProcessInfo* info)
    {
        fixed (char* l = (line + "\0").ToCharArray()) return CreateProcessW(null, l, 0, 0, true, 0x80000 | 0x400 | 0x8000000, env, at, start, info);
    }

    // ---------------- Windows ----------------

    [StructLayout(LayoutKind.Sequential)] struct Capabilities { public nint Sid, List; public uint Count, Reserved; }
    [StructLayout(LayoutKind.Sequential)] struct ProcessInfo { public nint Process, Thread; public uint Pid, Tid; }
    [StructLayout(LayoutKind.Sequential)] struct StartInfo
    {
        public int Size; public nint Reserved, Desktop, Title; public int X, Y, W, H, Columns, Rows, Fill, Flags; public short Show, More; public nint MoreAt, In, Out, Err, List;
    }
    [StructLayout(LayoutKind.Sequential)] struct JobLimits
    {
        public long ProcessTime, JobTime; public uint Flags; public nuint Least, MostSet; public uint Processes; public nuint Affinity; public uint Priority, Scheduling;
        public ulong Io1, Io2, Io3, Io4, Io5, Io6; public nuint ProcessMemory, JobMemory, PeakProcess, PeakJob;
    }

    [LibraryImport("userenv.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int CreateAppContainerProfile(string name, string display, string about, nint capabilities, uint count, out nint sid);
    [LibraryImport("userenv.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int DeriveAppContainerSidFromAppContainerName(string name, out nint sid);
    [LibraryImport("userenv.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int GetAppContainerFolderPath(string sid, out string path);
    [LibraryImport("advapi32.dll")] private static partial nint FreeSid(nint sid);
    [LibraryImport("kernel32.dll", SetLastError = true)] private static partial nint CreateJobObjectW(nint security, nint name);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetInformationJobObject(nint job, int kind, void* info, int size);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool TerminateJobObject(nint job, uint code);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nint size);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UpdateProcThreadAttribute(nint list, uint flags, nint attribute, void* value, nint size, nint old, nint back);
    [LibraryImport("kernel32.dll")] private static partial void DeleteProcThreadAttributeList(nint list);
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcessW(string? app, char* line, nint process, nint thread, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint flags, char* env, string at, StartInfo* start, ProcessInfo* info);
    [LibraryImport("kernel32.dll")] private static partial uint WaitForSingleObject(nint handle, uint ms);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetExitCodeProcess(nint process, out uint code);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint handle);
}
