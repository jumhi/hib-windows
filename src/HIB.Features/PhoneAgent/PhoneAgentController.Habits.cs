// H.I.B: remember, forget and routines (SPACE.md §25).
using System.Text.Json.Nodes;

namespace HIB.Features.PhoneAgent;

public sealed partial class PhoneAgentController
{
    /// <summary>What it remembers on this PC.</summary>
    public AssistantHabits Habits { get; }

    private async Task<ToolResult?> OnHabitsAsync(string name, JsonObject input, CancellationToken ct)
    {
        string Str(string k) => Json.Str(input[k]) ?? "";
        switch (name)
        {
            case "remember":
                if (Habits.Remember(Str("note")) is { } no) return new ToolResult(no, IsError: true);
                AppendAction("Remember: " + MemoryRules.Clean(Str("note")));
                return new ToolResult("It will be remembered on this PC.");
            case "forget":
            {
                var gone = Habits.Forget(Str("about"));
                AppendAction(gone.Count == 0 ? "Nothing to forget" : "Forget: " + string.Join("; ", gone));
                return new ToolResult(gone.Count == 0 ? "Nothing like that is remembered." : "Forgotten: " + string.Join("; ", gone));
            }
            case "routine": return await RoutineAsync(Str("action"), Str("what"), Str("time"), Str("days"), ct);
            default: return null;
        }
    }

    private async Task<ToolResult> RoutineAsync(string action, string what, string time, string days, CancellationToken ct)
    {
        switch (action)
        {
            case "list":
                return new ToolResult(Habits.Routines.Count == 0 ? "There are no routines." : string.Join("\n", Habits.Routines.Select(r => $"{r.Id}: “{r.Text}”, {r.Says()}{(r.On ? "" : " (off)")}")));
            case "remove":
                if (Habits.Routines.FirstOrDefault(r => r.Id == what) is not { } old) return new ToolResult("Give the id from action list.", IsError: true);
                Habits.RemoveRoutine(old.Id);
                AppendAction($"Remove the routine “{old.Text}”");
                return new ToolResult("Removed.");
            case "add":
            {
                var text = MemoryRules.Clean(what, 600);
                if (text.Length < 3 || Routine.Time(time) is not { } at || Routine.When(days) is not { } when)
                    return new ToolResult("It needs what to do, a time like 08:00, and days: empty for every day, weekdays, mon,wed or a date like 2026-12-24.", IsError: true);
                if (Habits.Routines.Count >= Routine.Most) return new ToolResult($"There are {Routine.Most} routines already. Remove one first.", IsError: true);
                var r = new Routine("", text, at.Hour, at.Minute, when.Days, when.Once);
                if (r.Next(DateTime.Now) is not { } next) return new ToolResult("That time has passed already.", IsError: true);
                // It will work without anybody watching, so this is always asked.
                if (!await ApproveAsync($"Do this by itself, {r.Says()}?\n\n“{text}”", ct, own: true))
                    return new ToolResult("denied: the user doesn't want this routine.", IsError: true, Finished: ct.IsCancellationRequested);
                Habits.Add(text, at.Hour, at.Minute, when.Days, when.Once);
                AppendAction($"Routine: {text}, {r.Says()}");
                return new ToolResult($"Set up. Next time: {next:ddd d MMM, HH:mm}. This PC has to be on and H.I.B open then.");
            }
            default: return new ToolResult("action is add, list or remove.", IsError: true);
        }
    }
}
