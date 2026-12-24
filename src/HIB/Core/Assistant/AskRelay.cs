// H.I.B: what is asked on the phone is done by this PC's assistant (docs/SPACE.md §24.3). The phone sees the steps and answers the questions.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using HIB.Core.Link;
using HIB.Core.Space;
using HIB.Features.PhoneAgent;

namespace HIB.Core.Assistant;

public sealed class AskRelay : IDisposable
{
    const int Longest = 4000, MostSteps = 40, StepLength = 600, AnswerLength = 6000;
    readonly LinkBus _bus;
    readonly PhoneAgentController _agent;
    readonly Action<Action> _ui;
    readonly TimeSpan _pause;
    string? _id;
    bool _waiting;

    /// <param name="ui">Runs something on the assistant's thread.</param>
    public AskRelay(LinkBus bus, PhoneAgentController agent, Action<Action> ui, TimeSpan? pause = null)
    {
        (_bus, _agent, _ui, _pause) = (bus, agent, ui, pause ?? TimeSpan.FromMilliseconds(250));
        bus.Heard += OnHeard;
        bus.Linked += OnLinked;
        agent.PropertyChanged += OnChanged;
        agent.Steps.CollectionChanged += OnChanged;
    }

    /// <summary>The assistant works for the phone now.</summary>
    public bool IsOn => _id is not null;

    void OnHeard(string from, string type, JsonElement d)
    {
        if (from != SpaceIds.Phone || d.ValueKind != JsonValueKind.Object || d.Str("id") is not { Length: > 0 and < 100 } id) return;
        switch (type)
        {
            case "aiAsk" when d.Str("text")?.Trim() is { Length: > 0 and <= Longest } text: _ui(() => Ask(id, text)); break;
            case "aiAnswer": { var said = d.Str("text")?.Trim(); _ui(() => { if (id == _id && _agent.PendingQuestion is not null) _agent.AnswerQuestion(string.IsNullOrEmpty(said) ? null : said); }); break; }
            case "aiYes":
            {
                var (ask, yes, always) = (d.Str("ask"), d.Bool("yes") ?? false, d.Bool("always") ?? false);
                _ui(() =>
                {
                    // A yes is for the question that was read.
                    if (id != _id || _agent.PendingConfirmation is not { } now || ask != now) return;
                    if (yes && always && _agent.CanAlways) _agent.ApproveAlways(); else _agent.ResolveConfirmation(yes);
                });
                break;
            }
            case "aiStop": _ui(() => { if (id == _id) _agent.Stop(); }); break;
        }
    }

    void Ask(string id, string text)
    {
        if (id == _id) { Send(); return; } // it asked twice: the answer got lost
        if (_agent.IsRunning) { Say(id, "busy"); return; }
        _agent.RefreshKeyState();
        if (!_agent.HasApiKey) { Say(id, "noKey"); return; }
        _id = id;
        _agent.Prompt = text;
        _agent.Run(fromPhone: true);
        _agent.Prompt = "";
        Send();
    }

    void Say(string id, string state) => _ = _bus.SendAsync(SpaceIds.Phone, "aiAskState", new { id, state });
    void OnLinked(string id, bool on) { if (on && id == SpaceIds.Phone) _ui(() => { if (_id is not null) Send(); }); }

    void OnChanged(object? s, EventArgs e)
    {
        if (_id is null || _waiting) return;
        _waiting = true;
        _ = Task.Delay(_pause).ContinueWith(_ => _ui(() => { _waiting = false; if (_id is not null) Send(); }), TaskScheduler.Default);
    }

    void Send()
    {
        if (_id is not { } id) return;
        // A task that began starts with what was asked; one that couldn't has only its problem.
        var ran = _agent.Steps.FirstOrDefault()?.Kind == PhoneAgentStepKind.User;
        var steps = _agent.Steps.Where(x => x.Kind != PhoneAgentStepKind.User).TakeLast(MostSteps).ToList();
        var state = _agent.IsRunning ? "working" : !ran || steps.LastOrDefault()?.Kind == PhoneAgentStepKind.Error ? "failed"
            : _agent.Status == "Stopped" ? "stopped" : steps.LastOrDefault()?.Kind == PhoneAgentStepKind.Done ? "done" : "failed";
        var d = new JsonObject
        {
            ["id"] = id, ["state"] = state, ["status"] = _agent.Status,
            ["steps"] = new JsonArray(steps.Select(x => (JsonNode)new JsonObject { ["k"] = Word(x.Kind), ["t"] = Short(x) }).ToArray()),
        };
        if (_agent.PendingQuestion is { } q) { d["question"] = q; d["choices"] = new JsonArray(); }
        if (_agent.PendingConfirmation is { } c) { d["confirm"] = c; d["always"] = _agent.CanAlways; }
        _ = _bus.SendAsync(SpaceIds.Phone, "aiAskState", d);
        if (state != "working") _id = null;
    }

    /// <summary>An answer comes whole; what it did on the way is only a line.</summary>
    static string Short(PhoneAgentStep s)
    {
        var most = s.Kind is PhoneAgentStepKind.Done or PhoneAgentStepKind.Error ? AnswerLength : StepLength;
        return s.Title.Length > most ? s.Title[..most] + "…" : s.Title;
    }

    static string Word(PhoneAgentStepKind k) => k switch
    {
        PhoneAgentStepKind.Thought => "thought", PhoneAgentStepKind.Action => "action", PhoneAgentStepKind.Question => "question",
        PhoneAgentStepKind.Confirmation => "confirm", PhoneAgentStepKind.Done => "done", PhoneAgentStepKind.Error => "error", _ => "info",
    };

    public void Dispose()
    {
        _bus.Heard -= OnHeard;
        _bus.Linked -= OnLinked;
        _agent.PropertyChanged -= OnChanged;
        _agent.Steps.CollectionChanged -= OnChanged;
    }
}
