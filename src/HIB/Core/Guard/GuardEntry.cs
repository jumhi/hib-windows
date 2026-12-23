// H.I.B Guard: the same HIB.exe started with other words. Nothing of the app runs then: no window, no settings, no log of the user's.
using System;
using System.Linq;

namespace HIB.Core.Guard;

/// <summary>Why it couldn't be put on or taken off, in words for the person.</summary>
public sealed class GuardSetupException(string message) : Exception(message);

public static class GuardEntry
{
    public const string ServiceFlag = "--guard", WorkerFlag = "--guard-worker", RemoveFlag = "--guard-remove";
    /// <summary>The elevated window: it needs the app's looks, so Program opens it, without anything else of the app.</summary>
    public const string SetupFlag = "--guard-setup";

    /// <summary>The exit code when this start was the guard's, else null. Before anything else in Main.</summary>
    public static int? Run(string[] args)
    {
        var first = args.FirstOrDefault();
        if (first is not (ServiceFlag or WorkerFlag or RemoveFlag)) return null;
        if (!OperatingSystem.IsWindows()) return 1;
        if (first == RemoveFlag)
        {
            try { Windows.GuardSetup.Remove(); return 0; } catch { return 1; }
        }
        return first == ServiceFlag ? Windows.GuardService.Run() : Windows.GuardWorker.Run(args);
    }
}
