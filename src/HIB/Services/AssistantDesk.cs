// H.I.B assistant on the desktop (docs/SPACE.md §20): the pill "Your assistant is using this computer" with Stop, and the
// computers the assistant here can use (this PC directly, the others over the peer link).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using HIB.Core.Assistant;
using HIB.Features.PhoneAgent;
using HIB.Views.Remote;

namespace HIB.Services;

public sealed class AssistantDesk : IAgentComputers, IDisposable
{
    public const string UsingText = "Your assistant is using this computer";
    public const string WaitingText = "Your assistant is waiting for you to finish";

    readonly AppController _app;
    readonly AssistantComputers _computers;

    public AssistantDesk(AppController app)
    {
        _app = app;
        _computers = app.Core.Assistant;
        Visit = new AssistantVisit(app);
        _computers.Host.Ink = Ink = new ScreenInk(app, Visit);
        _computers.Host.Changed += () => Ui.Post(Sync);
        _computers.Host.Stopped += (owner, run) =>
        {
            if (owner == AssistantHost.Here) Stopped?.Invoke(run);
        };
    }

    /// <summary>Does H.I.B show the assistant's own switches or its question? Set by the window's view model.</summary>
    public Func<bool> ShowsPermissions { set => _computers.Host.ShowsPermissions = value; }

    /// <summary>Another computer's assistant whose light is here now.</summary>
    public AssistantVisit Visit { get; }
    /// <summary>What an assistant draws on this screen to show something.</summary>
    public ScreenInk Ink { get; }

    // ---------------- the pill ----------------

    /// <summary>The pill on screen (UI thread), or null.</summary>
    public RemotePillWindow? Pill { get; private set; }

    void Sync()
    {
        var host = _computers.Host;
        if (!host.IsActive)
        {
            Pill?.Close();
            Pill = null;
            return;
        }
        var text = host.IsPaused ? WaitingText : UsingText;
        if (Pill is { IsVisible: true } shown)
        {
            if (shown.Text != text) shown.Text = text;
            return;
        }
        Pill?.Close();
        Pill = new RemotePillWindow(text, "Assistant", host.Stop)
        {
            NotAPerson = host.PutPointerAt,
            HiddenFromCapture = true,
            Down = _app.Remote.Pill is null ? 0 : 52,
        };
        if (_app.Screens.Primary is { } screen) Pill.ShowOn(screen);
        else Pill.Show();
    }

    // ---------------- the assistant here ----------------

    public event Action<string>? Stopped;

    public IReadOnlyList<AgentComputer> All()
        => _computers.All().Select(c => new AgentComputer(c.Id, c.Name, c.Platform, c.IsThis, c.Problem)).ToList();

    public Task<JsonObject> DoAsync(string id, string run, string op, JsonObject fields, CancellationToken ct) => _computers.DoAsync(id, run, op, fields, ct);

    public string Note => _computers.Host.Abilities?.Note ?? "";

    public Task<string> WakeAsync(string id, CancellationToken ct) => _app.WakeAsync(id).WaitAsync(ct);

    public Task<string?> SendAsync(string path, string id, CancellationToken ct) => _computers.SendAsync(path, id, ct);

    public void StepAside() => Ui.Post(() =>
    {
        if (_app.MainWindow is { IsVisible: true } w) w.WindowState = WindowState.Minimized;
    });

    public void ComeBack() => Ui.Post(() => _app.ShowMainWindow("agent"));

    public void Dispose()
    {
        _computers.Host.Ink = null;
        Ink.Dispose();
        Visit.Dispose();
        Pill?.Close();
        Pill = null;
    }
}
