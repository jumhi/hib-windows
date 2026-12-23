using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Principal;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using HIB.Core.Guard;
using HIB.Core.Platform;
using HIB.Services;
using HIB.ViewModels;

namespace HIB.Views;

/// <summary>H.I.B Guard's elevated window (see <see cref="GuardSetupViewModel"/>).</summary>
public partial class GuardSetupWindow : Window
{
    public GuardSetupWindow()
    {
        InitializeComponent();
        Icon = ImageUtil.WindowIcon();
        WindowDecorationProperties.SetElementRole(TitleStrip, WindowDecorationsElementRole.TitleBar);
        WindowFit.Keep(this);
    }

    public GuardSetupWindow(GuardSetupViewModel vm) : this()
    {
        DataContext = vm;
        vm.Close = Close;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.Phase) && vm.IsPassword) Ui.Post(() => PasswordBox.Focus()); };
        Opened += async (_, _) => await vm.StartAsync();
        Closed += (_, _) => vm.Dispose();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // Not in the middle of putting it on or taking it off.
        if (DataContext is GuardSetupViewModel { IsWorking: true } && !e.IsProgrammatic) e.Cancel = true;
        base.OnClosing(e);
    }

    /// <summary>The window for <c>--guard-setup &lt;pipe&gt;</c>, or null when nobody waits at the pipe.</summary>
    [SupportedOSPlatform("windows")]
    public static GuardSetupWindow? For(string pipe)
    {
        // The normal H.I.B may know who called, not act with these rights.
        var hib = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        try { hib.Connect(10_000); }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { hib.Dispose(); return null; }
        return new(new GuardSetupViewModel(new Actions(), hib));
    }

    [SupportedOSPlatform("windows")]
    sealed class Actions : IGuardSetupActions
    {
        public bool IsCurrent
        {
            get
            {
                if (!Core.Guard.Windows.GuardSetup.IsRunning) return false;
                using var pipe = CallAdmin();
                if (pipe is null) return false;
                try { return GuardTalk.AskAsync(pipe, new() { ["t"] = "status" }).WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult() is { } s && GuardStatus.Read(s)?.Version == Core.Install.InstallLayout.AppVersion; }
                catch (Exception e) when (e is IOException or TimeoutException) { return false; }
            }
        }
        public void Install(Action<string> step) => Core.Guard.Windows.GuardSetup.Install(PlatformShell.ExecutablePath, step);
        public void Remove() => Core.Guard.Windows.GuardSetup.Remove();
        public Stream? CallAdmin() => Core.Guard.Windows.GuardPipes.Call(Core.Guard.Windows.GuardPipes.Admin);
        public string[] SleepingAdapters() => Core.Wake.Windows.WakeAdapters.NotAllowed();
        public void LetAdaptersWake() => Core.Wake.Windows.WakeAdapters.Allow();
    }
}
