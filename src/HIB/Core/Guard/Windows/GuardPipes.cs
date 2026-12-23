// H.I.B Guard: its two local pipes. Who may open which is in the pipe's own rights, never decided by what a program says about itself:
// - Open: whoever is signed in at this PC (not over the network) may read and write, but not add an end of its own.
// - Admin: only the system and an elevated administrator; its high integrity label keeps the same person's normal programs out.
// Whoever calls also looks who answers: the process at the other end must be the running service, so a program that took the pipe's name
// before the guard started gets neither a password nor the window's trust.
using System;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace HIB.Core.Guard.Windows;

[SupportedOSPlatform("windows")]
public static class GuardPipes
{
    public const string Open = @"\\.\pipe\HIB-Guard", Admin = @"\\.\pipe\HIB-Guard-Admin";
    public const int MostMessage = 64 * 1024;
    // Read and write without "create another instance" (0x4), which the ordinary "write" would include.
    const uint ReadWrite = 0x12019B;
    const string OpenRights = "D:P(D;;GA;;;NU)(A;;GA;;;SY)(A;;0x12019b;;;IU)";
    const string AdminRights = "D:P(D;;GA;;;NU)(A;;GA;;;SY)(A;;0x12019b;;;BA)S:(ML;;NWNRNX;;;HI)";

    /// <summary>One more end of a pipe. The first must be the very first of that name, or somebody else holds it.</summary>
    static unsafe NamedPipeServerStream Listen(string name, bool first)
    {
        if (!GuardNative.ConvertStringSecurityDescriptorToSecurityDescriptorW(name == Admin ? AdminRights : OpenRights, 1, out var rights, 0)) throw new Win32Exception();
        try
        {
            var attributes = new GuardNative.SecurityAttributes { Length = (uint)sizeof(GuardNative.SecurityAttributes), Descriptor = rights };
            const uint duplex = 3, overlapped = 0x40000000, onlyFirst = 0x00080000, notFromTheNetwork = 8;
            var handle = GuardNative.CreateNamedPipeW(name, duplex | overlapped | (first ? onlyFirst : 0), notFromTheNetwork, 16, 4096, 4096, 0, &attributes);
            if (handle == -1) throw new Win32Exception();
            return new(PipeDirection.InOut, true, false, new SafePipeHandle(handle, true));
        }
        finally { GuardNative.LocalFree(rights); }
    }

    /// <summary>Serves a pipe until <paramref name="ct"/>: each caller gets <paramref name="serve"/> with its own end.</summary>
    public static async Task ServeAsync(string name, Func<Stream, CancellationToken, Task> serve, Action<string> log, CancellationToken ct)
    {
        var first = true;
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream end;
            try { end = Listen(name, first); }
            catch (Win32Exception e)
            {
                if (first) log($"another program holds a pipe of the guard's name (error {e.NativeErrorCode})");
                try { await Task.Delay(5000, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                continue;
            }
            first = false;
            try { await end.WaitForConnectionAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { end.Dispose(); return; }
            catch (IOException) { end.Dispose(); continue; }
            _ = Task.Run(async () =>
            {
                try { await serve(end, ct).ConfigureAwait(false); }
                catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
                finally { end.Dispose(); }
            }, CancellationToken.None);
        }
    }

    /// <summary>The process of the running service, or null.</summary>
    public static unsafe uint? ServicePid()
    {
        var manager = GuardNative.OpenSCManagerW(null, null, 1 /* CONNECT */);
        if (manager == 0) return null;
        try
        {
            var service = GuardNative.OpenServiceW(manager, GuardPlaces.Service, GuardNative.ServiceQueryStatus);
            if (service == 0) return null;
            try
            {
                GuardNative.ServiceStatusProcess s;
                return GuardNative.QueryServiceStatusEx(service, 0, &s, (uint)sizeof(GuardNative.ServiceStatusProcess), out _) && s.Status.State == GuardNative.Running ? s.ProcessId : null;
            }
            finally { GuardNative.CloseServiceHandle(service); }
        }
        finally { GuardNative.CloseServiceHandle(manager); }
    }

    /// <summary>Calls the guard. Null: it isn't running, or it isn't the guard that answers.</summary>
    public static unsafe Stream? Call(string name)
    {
        if (ServicePid() is not { } guard) return null;
        for (var i = 0; ; i++)
        {
            // The other side learns who calls but can't act in their name.
            const uint overlapped = 0x40000000, onlyIdentify = 0x00100000 | 0x00010000;
            var handle = GuardNative.CreateFileW(name, ReadWrite, 0, null, 3 /* OPEN_EXISTING */, overlapped | onlyIdentify, 0);
            if (handle == -1)
            {
                if (Marshal.GetLastPInvokeError() != 231 /* PIPE_BUSY */ || i == 5) return null;
                GuardNative.WaitNamedPipeW(name, 500);
                continue;
            }
            if (!GuardNative.GetNamedPipeServerProcessId(handle, out var pid) || pid != guard) { GuardNative.CloseHandle(handle); return null; }
            return new NamedPipeClientStream(PipeDirection.InOut, true, new SafePipeHandle(handle, true));
        }
    }
}

/// <summary>JSON messages on a local pipe.</summary>
public static class GuardTalk
{
    public static Task SayAsync(Stream pipe, JsonObject message, CancellationToken ct = default) => GuardFrames.WriteAsync(pipe, Encoding.UTF8.GetBytes(message.ToJsonString()), ct);

    /// <summary>Null: the other side is gone or doesn't speak this.</summary>
    public static async Task<JsonObject?> HearAsync(Stream pipe, CancellationToken ct = default)
    {
        var body = await GuardFrames.ReadAsync(pipe, 64 * 1024, ct).ConfigureAwait(false);
        return body is null ? null : GuardLocal.Parse(body);
    }

    public static async Task<JsonObject?> AskAsync(Stream pipe, JsonObject message, CancellationToken ct = default)
    {
        await SayAsync(pipe, message, ct).ConfigureAwait(false);
        return await HearAsync(pipe, ct).ConfigureAwait(false);
    }
}
