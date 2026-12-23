// H.I.B — installs itself per user into %LOCALAPPDATA%\Programs\H.I.B (no admin rights) and removes
// itself again. The Windows-only parts (registry, .lnk files, processes) sit behind IInstallShell so
// the orchestration runs, and is tested, on any OS.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace HIB.Core.Install;

/// <summary>Registry, shortcuts and processes: the OS side of an install.</summary>
public interface IInstallShell
{
    string? ReadUninstallValue(string name);
    void WriteUninstallEntry(IReadOnlyList<UninstallValue> values);
    void DeleteUninstallEntry();

    string? ReadRunEntry();
    void WriteRunEntry(string command);
    void DeleteRunEntry();

    /// <param name="icon">Whose icon it shows, when it's not the target's.</param>
    /// <param name="minimized">Its window starts minimised.</param>
    void CreateShortcut(string path, string target, string arguments, string description, string? icon = null, bool minimized = false);
    /// <summary>Points the Explorer "Send to" shortcuts H.I.B made at <paramref name="exePath"/>.</summary>
    void RetargetSendToShortcuts(string exePath);
    void RemoveSendToShortcuts();

    /// <summary>Asks every other running H.I.B to quit (pipe), then ends what's left, plus adb/scrcpy run from <paramref name="installDir"/>.</summary>
    void CloseRunningCopies(string installDir, int selfPid);

    /// <summary>Deletes <paramref name="dir"/> once this process has exited (a detached cmd).</summary>
    void ScheduleFolderRemoval(string dir);
}

/// <summary>Where an install puts things (all per user).</summary>
public sealed record InstallPaths(string InstallDir, string StartMenuShortcut, string DesktopShortcut, IReadOnlyList<string> DataDirs)
{
    public string InstalledExe => InstallLayout.InstalledExe(InstallDir);
    public string DefaultInstallDir { get; init; } = InstallDir;
    public string GoBackShortcut => InstallLayout.GoBackShortcut(StartMenuShortcut);

    /// <summary>This user's real folders.</summary>
    public static InstallPaths ForThisUser()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        if (string.IsNullOrEmpty(programs)) programs = Path.Combine(roaming, "Microsoft", "Windows", "Start Menu", "Programs");
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var dataDirs = new List<string> { HIB.Core.Pairing.AppPaths.DataDir, Path.Combine(roaming, "HIB"), Path.Combine(roaming, "H.I.B") }
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var dir = InstallLayout.InstallDir(local);
        return new InstallPaths(dir, InstallLayout.StartMenuShortcut(programs), InstallLayout.DesktopShortcut(desktop), dataDirs);
    }
}

/// <summary>What gets installed: an exe plus its tools (embedded zip in the Setup build, or the tools folder next to a portable copy).</summary>
public sealed class InstallSource
{
    public required string ExePath { get; init; }
    /// <summary>Opens the embedded tools zip, or null.</summary>
    public Func<Stream?> OpenToolsZip { get; init; } = () => null;
    /// <summary>A tools folder to copy from (a portable copy's), or null.</summary>
    public string? ToolsDir { get; init; }

    /// <summary>The running H.I.B: its embedded tools (Setup build) or its tools folder (unzipped copy).</summary>
    public static InstallSource FromRunningApp(string exePath)
    {
        var dir = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory;
        var tools = Path.Combine(dir, InstallLayout.ToolsFolder);
        return new InstallSource
        {
            ExePath = exePath,
            OpenToolsZip = () => typeof(InstallSource).Assembly.GetManifestResourceStream(InstallLayout.ToolsResource),
            ToolsDir = Directory.Exists(tools) ? tools : null,
        };
    }

    /// <summary>True for the Setup build (tools embedded).</summary>
    public bool HasEmbeddedTools
    {
        get
        {
            using var s = OpenToolsZip();
            return s is not null;
        }
    }
}

public sealed record InstallProgress(double Fraction, string Status);

/// <summary>The current install on this PC (if any).</summary>
public sealed record InstallState(string InstallDir, string? Version, bool ExeExists, bool HasDesktopShortcut, bool HasRunEntry)
{
    public InstallKind KindFor(string setupVersion) => UpgradeDecision.Decide(Version, ExeExists, setupVersion);
}

public sealed class InstallException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>Only trying it out said no: the user may install it anyway.</summary>
    public bool CanInsist { get; init; }
}

public sealed class Installer(IInstallShell shell, InstallPaths paths)
{
    public IInstallShell Shell { get; } = shell;
    public InstallPaths Paths { get; } = paths;

    /// <summary>Asks an H.I.B whether it can run on this PC (its <c>--check</c>), without touching the one that's installed.</summary>
    public Func<string, HIB.Services.CheckResult> TryOut { get; set; } = RunCheck;

    /// <summary>What trying it out found, for the last page; null when it wasn't tried.</summary>
    public HIB.Services.CheckResult? Tried { get; private set; }

    /// <summary>The H.I.B from before couldn't be kept (no room): the user should know that there's no way back.</summary>
    public bool NoWayBack { get; private set; }

    static HIB.Services.CheckResult RunCheck(string exe)
    {
        if (!OperatingSystem.IsWindows()) return new(HIB.Services.CheckResult.Ok, "ok");
        var answer = Path.Combine(Path.GetTempPath(), "hib-check-" + Guid.NewGuid().ToString("N")[..8] + ".txt");
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add(HIB.Services.SelfCheck.Flag);
            start.ArgumentList.Add(answer);
            using var p = System.Diagnostics.Process.Start(start);
            if (p is null) return new(HIB.Services.CheckResult.Bad, "It didn't start");
            int? code = null;
            // It ends itself after 45 seconds; unpacking a new file the first time takes a while too.
            if (p.WaitForExit(90_000)) code = p.ExitCode; else try { p.Kill(true); } catch { }
            string? text = null;
            try { text = File.ReadAllText(answer); } catch { }
            return HIB.Services.SelfCheck.Read(code, text);
        }
        catch (Exception e) { return new(HIB.Services.CheckResult.Bad, e.Message); }
        finally { TryDelete(answer); }
    }

    /// <summary>The installer for this PC: the real Windows shell on Windows, a no-op shell elsewhere (dev only).</summary>
    public static Installer ForThisPc()
        => new(OperatingSystem.IsWindows() ? new WindowsInstallShell() : new NullInstallShell(), InstallPaths.ForThisUser());

    /// <summary>Install folder from the uninstall entry when it's one we may manage, else the default.</summary>
    public string ResolveInstallDir()
    {
        var registered = Shell.ReadUninstallValue("InstallLocation");
        return registered is not null && InstallLayout.IsSafeToRemove(registered, Paths.DefaultInstallDir, File.Exists)
            ? registered
            : Paths.InstallDir;
    }

    public InstallState ReadState()
    {
        var dir = ResolveInstallDir();
        return new InstallState(dir, Shell.ReadUninstallValue("DisplayVersion"), File.Exists(InstallLayout.InstalledExe(dir)),
            File.Exists(Paths.DesktopShortcut), Shell.ReadRunEntry() is not null);
    }

    /// <summary>
    /// Tries the new H.I.B out first; when it can't run here nothing is changed. Then closes H.I.B, keeps the old one as a way back,
    /// copies HIB.exe and the tools, adds the Start menu shortcut (and the one on the desktop: true adds it, false removes it, null
    /// leaves it as it is), registers the Settings › Apps entry and re-points Start with Windows / Send to at the installed exe.
    /// Settings and pairings (%APPDATA%\HIB) are never touched, so an update keeps them.
    /// <paramref name="anyway"/>: the user read why it may not run here and wants it all the same; then there must be a way back.
    /// </summary>
    public string Install(InstallSource source, bool? desktopShortcut, IProgress<InstallProgress>? progress = null, int? selfPid = null, bool anyway = false)
    {
        var dir = Paths.InstallDir;
        var exe = InstallLayout.InstalledExe(dir);
        void Report(double f, string s) => progress?.Report(new InstallProgress(Math.Clamp(f, 0, 1), s));

        var fresh = !InstallLayout.SamePath(source.ExePath, exe);
        HIB.Services.CheckResult? tried = null;
        (Tried, NoWayBack) = (null, false);
        if (fresh && !anyway)
        {
            Report(0.01, "Trying it out on this PC…");
            tried = TryOut(source.ExePath);
            if (tried.Code == HIB.Services.CheckResult.Bad)
                throw new InstallException((File.Exists(exe) ? "This version can't run on this PC, so nothing was changed. The H.I.B you have still works." : "H.I.B can't run on this PC, so nothing was changed.")
                                           + $"\n\nWhy: {tried.Text}") { CanInsist = true };
        }

        Report(0.04, "Closing H.I.B…");
        Shell.CloseRunningCopies(dir, selfPid ?? Environment.ProcessId);

        Report(0.08, "Copying H.I.B…");
        Directory.CreateDirectory(dir);
        var keep = fresh ? KeepBefore(source.ExePath, exe, InstallLayout.BeforeExe(dir)) : Keep.Nothing;
        var kept = keep == Keep.Kept;
        if (kept) KeepData(InstallLayout.BeforeDataDir(dir));
        NoWayBack = keep == Keep.Failed;
        if (NoWayBack && anyway) throw new InstallException("There's no room to keep the H.I.B you have, so nothing was changed: without it there would be no way back. Make some room on this disk and try again.") { CanInsist = true };
        try
        {
            if (fresh) CopyWithRetry(source.ExePath, exe, f => Report(0.08 + f * 0.5, "Copying H.I.B…"));
            Report(0.6, "Unpacking adb and scrcpy…");
            CopyTools(source, dir, f => Report(0.6 + f * 0.25, "Unpacking adb and scrcpy…"));
        }
        catch when (kept)
        {
            // Half done is worse than not done: the old one goes back.
            try { File.Copy(InstallLayout.BeforeExe(dir), exe, true); } catch { }
            throw;
        }
        if (tried?.Code == HIB.Services.CheckResult.Still && Paths.DataDirs.Count > 0) HIB.Services.DeskStart.KeepStill(Paths.DataDirs[0], InstallLayout.AppVersion, tried.Text == HIB.Services.SelfCheck.ByDriver);
        else if (tried?.Code == HIB.Services.CheckResult.Ok && Paths.DataDirs.Count > 0) HIB.Services.DeskStart.ForgetCheck(Paths.DataDirs[0]);
        Tried = tried;

        Report(0.86, "Adding H.I.B to the Start menu…");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Paths.StartMenuShortcut)!);
            Shell.CreateShortcut(Paths.StartMenuShortcut, exe, "", "Your phone and your computers, together.");
            if (desktopShortcut == true) Shell.CreateShortcut(Paths.DesktopShortcut, exe, "", "Your phone and your computers, together.");
            else if (desktopShortcut == false) TryDelete(Paths.DesktopShortcut);
            var before = InstallLayout.BeforeExe(dir);
            if (InstallLayout.SamePath(source.ExePath, before)) TryDelete(Paths.GoBackShortcut); // gone back: there's nothing before this one
            else if (File.Exists(before))
            {
                var script = Path.Combine(Path.GetDirectoryName(before)!, InstallLayout.GoBackScript);
                File.WriteAllText(script, GoBack.Script);
                Shell.CreateShortcut(Paths.GoBackShortcut, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"), GoBack.Arguments(script, Paths.GoBackShortcut),
                    "Puts the H.I.B from before the last update back. Your settings and phones stay.", icon: before, minimized: true);
            }
        }
        catch (Exception ex) { throw new InstallException("Couldn't add the Start menu shortcut: " + ex.Message, ex); }

        Report(0.92, "Registering with Windows…");
        if (Shell.ReadRunEntry() is not null) Shell.WriteRunEntry(InstallLayout.RunCommand(exe));
        try { Shell.RetargetSendToShortcuts(exe); } catch { /* the app re-creates them on start */ }
        Shell.WriteUninstallEntry(UninstallEntry.Build(dir, InstallLayout.AppVersion, FolderSize(dir), DateTime.Now));

        Report(1, "Installed");
        return exe;
    }

    /// <summary>
    /// Removes H.I.B: closes it, removes Start with Windows, the shortcuts, the Send to entries and the
    /// Settings › Apps entry, optionally the data folder, then the install folder (after this process exits
    /// when it runs from there). Returns the folder that is (being) removed, or null.
    /// </summary>
    public string? Uninstall(bool deleteData, string? runningExe = null, int? selfPid = null)
    {
        var dir = ResolveInstallDir();
        Shell.CloseRunningCopies(dir, selfPid ?? Environment.ProcessId);

        Shell.DeleteRunEntry();
        TryDelete(Paths.StartMenuShortcut);
        TryDelete(Paths.DesktopShortcut);
        TryDelete(Paths.GoBackShortcut);
        try { Shell.RemoveSendToShortcuts(); } catch { }
        Shell.DeleteUninstallEntry();

        if (deleteData)
            foreach (var data in Paths.DataDirs.Append(InstallLayout.BeforeDataDir(dir)))
                TryDeleteDir(data);

        if (!InstallLayout.IsSafeToRemove(dir, Paths.DefaultInstallDir, File.Exists)) return null;
        if (runningExe is not null && InstallLayout.IsInside(runningExe, dir))
        {
            Shell.ScheduleFolderRemoval(dir);
        }
        else if (!TryDeleteDir(dir))
        {
            Shell.ScheduleFolderRemoval(dir);
        }
        return dir;
    }

    // ---------------- files ----------------

    /// <summary>
    /// The installed H.I.B becomes the way back, unless it's the same as the new one (then the one kept before stays). An H.I.B that is
    /// being put back is itself the kept one: nothing to keep.
    /// </summary>
    static Keep KeepBefore(string fresh, string installed, string before)
    {
        if (!File.Exists(installed) || InstallLayout.SamePath(fresh, before) || SameFile(fresh, installed)) return Keep.Nothing;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(before)!);
            File.Copy(installed, before + ".new", true);
            File.Move(before + ".new", before, true);
            return Keep.Kept;
        }
        catch { TryDelete(before + ".new"); return Keep.Failed; }
    }
    enum Keep { Nothing, Kept, Failed }

    /// <summary>
    /// The settings and keys as they are now, next to the H.I.B that made them (the keys stay locked to this user). Not what was received or
    /// is on its way, nor the phone's icons, which it sends again. Without room for it the update goes on: it doesn't change the real ones.
    /// </summary>
    void KeepData(string to)
    {
        if (Paths.DataDirs.FirstOrDefault(Directory.Exists) is not { } from) return;
        var fresh = to + ".new";
        TryDeleteDir(fresh);
        try
        {
            foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetRelativePath(from, file);
                if (name.Split('/', '\\') is [var folder, _, ..] && NotKept.Contains(folder, StringComparer.OrdinalIgnoreCase)) continue;
                var target = Path.Combine(fresh, name);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, true);
            }
            if (!TryDeleteDir(to) || !Directory.Exists(fresh)) return;
            Directory.Move(fresh, to);
        }
        catch (Exception e) { HIB.Services.Crash.Write("setup: the settings weren't copied: " + e.Message); }
        finally { TryDeleteDir(fresh); }
    }
    static readonly string[] NotKept = ["incoming", "outgoing", "AppIcons"];

    static bool SameFile(string a, string b)
    {
        if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
        using var x = File.OpenRead(a);
        using var y = File.OpenRead(b);
        return SHA256.HashData(x).AsSpan().SequenceEqual(SHA256.HashData(y));
    }

    /// <summary>Embedded zip first, then a portable copy's tools folder; none → the installed tools stay as they are.</summary>
    void CopyTools(InstallSource source, string dir, Action<double> fraction)
    {
        var toolsDir = Path.Combine(dir, InstallLayout.ToolsFolder);
        using var zipStream = source.OpenToolsZip();
        if (zipStream is not null)
        {
            using var zip = new ZipArchive(zipStream, ZipArchiveMode.Read);
            var byName = zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name))
                .GroupBy(e => e.FullName.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var entries = InstallFiles.SafeToolPaths(byName.Keys);
            for (var i = 0; i < entries.Count; i++)
            {
                var e = byName[entries[i]];
                var target = Path.Combine(toolsDir, entries[i].Replace('/', Path.DirectorySeparatorChar));
                WriteIfChanged(target, () => e.Open(), e.Length);
                fraction((i + 1) / (double)entries.Count);
            }
            RemoveStale(toolsDir, entries);
            return;
        }
        if (source.ToolsDir is { } from && Directory.Exists(from) && !InstallLayout.SamePath(from, toolsDir))
        {
            var files = Directory.GetFiles(from, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(from, f).Replace(Path.DirectorySeparatorChar, '/')).ToList();
            var entries = InstallFiles.SafeToolPaths(files);
            for (var i = 0; i < entries.Count; i++)
            {
                var src = Path.Combine(from, entries[i].Replace('/', Path.DirectorySeparatorChar));
                var target = Path.Combine(toolsDir, entries[i].Replace('/', Path.DirectorySeparatorChar));
                WriteIfChanged(target, () => File.OpenRead(src), new FileInfo(src).Length);
                fraction((i + 1) / (double)entries.Count);
            }
            RemoveStale(toolsDir, entries);
        }
    }

    static void RemoveStale(string toolsDir, IReadOnlyList<string> entries)
    {
        if (!Directory.Exists(toolsDir)) return;
        var existing = Directory.GetFiles(toolsDir, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(toolsDir, f).Replace(Path.DirectorySeparatorChar, '/')).ToList();
        foreach (var stale in InstallFiles.Stale(existing, entries))
            TryDelete(Path.Combine(toolsDir, stale.Replace('\\', Path.DirectorySeparatorChar)));
    }

    /// <summary>Skips a file that is already identical (a running adb.exe can stay); otherwise writes it via a temp file.</summary>
    static void WriteIfChanged(string target, Func<Stream> open, long length)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (File.Exists(target) && new FileInfo(target).Length == length)
        {
            using var a = open();
            using var b = File.OpenRead(target);
            if (SHA256.HashData(a).AsSpan().SequenceEqual(SHA256.HashData(b))) return;
        }
        var tmp = target + ".new";
        using (var input = open())
        using (var output = File.Create(tmp))
            input.CopyTo(output);
        MoveWithRetry(tmp, target);
    }

    static void CopyWithRetry(string from, string to, Action<double> fraction)
    {
        var tmp = to + ".new";
        try
        {
            using var input = File.OpenRead(from);
            using var output = File.Create(tmp);
            var buffer = new byte[1 << 20];
            long total = input.Length, done = 0;
            int n;
            while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                output.Write(buffer, 0, n);
                done += n;
                fraction(total == 0 ? 1 : done / (double)total);
            }
        }
        catch (Exception ex)
        {
            TryDelete(tmp);
            throw new InstallException($"Couldn't copy H.I.B: {ex.Message}", ex);
        }
        MoveWithRetry(tmp, to);
    }

    static void MoveWithRetry(string tmp, string target)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(tmp, target, overwrite: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 20)
            {
                Thread.Sleep(250);
            }
            catch (Exception ex)
            {
                TryDelete(tmp);
                throw new InstallException($"{Path.GetFileName(target)} is in use. Quit H.I.B (and adb or scrcpy) and try again.", ex);
            }
        }
    }

    public static long FolderSize(string dir)
    {
        try { return Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length); }
        catch { return 0; }
    }

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    static bool TryDeleteDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            return true;
        }
        catch { return false; }
    }
}

/// <summary>Off Windows: no registry, shortcuts or processes (lets the Setup window run on a dev Mac).</summary>
public sealed class NullInstallShell : IInstallShell
{
    public string? ReadUninstallValue(string name) => null;
    public void WriteUninstallEntry(IReadOnlyList<UninstallValue> values) { }
    public void DeleteUninstallEntry() { }
    public string? ReadRunEntry() => null;
    public void WriteRunEntry(string command) { }
    public void DeleteRunEntry() { }
    public void CreateShortcut(string path, string target, string arguments, string description, string? icon = null, bool minimized = false) { }
    public void RetargetSendToShortcuts(string exePath) { }
    public void RemoveSendToShortcuts() { }
    public void CloseRunningCopies(string installDir, int selfPid) { }
    public void ScheduleFolderRemoval(string dir) { }
}
