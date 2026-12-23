// H.I.B Guard: the same HIB.exe started with other words. Nothing of the app runs then: no window, no settings, no log of the user's.
using System;
using System.Linq;

namespace HIB.Core.Guard;

public static class GuardEntry
{
    public const string ServiceFlag = "--guard", WorkerFlag = "--guard-worker";

    /// <summary>The exit code when this start was the guard's, else null. Before anything else in Main.</summary>
    public static int? Run(string[] args)
    {
        var first = args.FirstOrDefault();
        if (first is not (ServiceFlag or WorkerFlag)) return null;
        if (!OperatingSystem.IsWindows()) return 1;
        return first == ServiceFlag ? Windows.GuardService.Run() : Windows.GuardWorker.Run(args);
    }
}
