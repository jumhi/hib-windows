using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HIB.ViewModels;
using HIB.Views;

namespace HIB.FakePhone;

/// <summary>Presses everything on every page: each button does something you can see, and Back always ends at the desk.</summary>
public class DeskPressTests
{
    static readonly string? ShotDir = Environment.GetEnvironmentVariable("HIB_DESIGN_DIR");

    /// <summary>Goes out to the internet, ends the test itself, or only does something on a real Windows PC.</summary>
    static readonly string[] NotHere = ["Try it", "Let it through the Windows firewall", "Open OBS"];

    static List<Button> Buttons(MainWindow w) => w.GetVisualDescendants().OfType<Panel>().First(p => p.Name == "PageRoom").GetVisualDescendants().OfType<Button>()
        .Concat(w.GetVisualDescendants().OfType<Panel>().First(p => p.Name == "Foot").GetVisualDescendants().OfType<Button>())
        .Where(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled && b.TemplatedParent is null or ComboBox).ToList();

    static string Name(Button b) => AutomationProperties.GetName(b) is { Length: > 0 } n ? n : b.Content as string ?? string.Join(" ", b.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

    static void Press(Button b)
    {
        var peer = ControlAutomationPeer.CreatePeerForElement(b);
        if (peer is IInvokeProvider i) i.Invoke();
        else if (peer is IToggleProvider t) t.Toggle();
        else if (peer is ISelectionItemProvider s) s.Select();
    }

    static string State(DeskHarness h)
    {
        var toggles = string.Join("", h.Window.GetVisualDescendants().OfType<ToggleButton>().Where(t => t.IsEffectivelyVisible).Select(t => t.IsChecked == true ? 1 : 0));
        lock (DeskHarness.Opened)
            return string.Join("|", Buttons(h.Window).Count, h.Main.Place, h.Main.News, h.Texts(), toggles, DeskHarness.Opened.Count, h.Controller.Toasts.OpenToasts.Count, h.Controller.Room.Window?.IsVisible,
                h.Features?.Setup.Window?.IsVisible, h.Phone!.History.Count(m => m.Type is not ("ping" or "pong" or "look" or "macInfo" or "status" or "screensInfo" or "desktopsRequest")), h.Copies);
    }

    [AvaloniaFact]
    public async Task Everything_that_can_be_pressed_does_something_and_back_ends_at_the_desk()
    {
        await using var h = await DeskHarness.StartAsync();
        var file = Path.Combine(h.Host.Root, "holiday.txt");
        File.WriteAllText(file, "sea");
        SpaceActions.Picks = () => [file];
        var report = new List<string>();
        var dead = new List<string>();
        var places = new[] { "desk", "device:self", "device:self#settings", "device:phone", "device:phone#settings", $"device:{DeskHarness.Mac}", $"device:{DeskHarness.Mac}#settings", $"device:{DeskHarness.Office}", $"device:{DeskHarness.Office}#settings", "notifications", "apps", "files", "agent" }
            .Concat(Area.All.Select(a => a.Key)).Concat(SettingsCatalog.Details.Select(d => d.Key)).ToList();
        try
        {
            foreach (var place in places)
            {
                async Task GoAsync()
                {
                    if (!h.Host.Core.Link.IsConnected) await h.AgainAsync();
                    if (h.Main.Notifications.Items.Count < 2 || h.Main.Apps.Apps.Count < 5) { await h.TellAsync(); await RoamUiTests.PumpUntil(() => h.Main.Notifications.Items.Count >= 2, 2000); }
                    foreach (var d in h.Host.Core.Space.Devices) h.Controller.Desk.SetNotAway(d.Id, false);
                    h.Controller.Room.Close();
                    h.Features!.Setup.Window?.Close();
                    foreach (var d in h.Host.Core.Space.Devices) h.Host.Core.Style.Set(HIB.Core.Look.StyleRules.Hide(d.Id), (bool?)null);
                    // What the last press started is over before the next one, or its late answer would hide this one's.
                    await RoamUiTests.PumpUntil(() => !h.Features!.Launcher.IsStarting, 5000);
                    h.Features!.Agent.Steps.Clear();
                    await RoamUiTests.PumpUntil(() => false, 20);
                    foreach (var t in h.Controller.Toasts.OpenToasts.ToList()) t.Close();
                    h.Main.Navigate("desk");
                    h.Main.Navigate(place);
                    h.Settle(6);
                    foreach (var f in h.Window.GetVisualDescendants().OfType<Expander>().Where(e => !e.IsExpanded)) f.IsExpanded = true;
                    foreach (var f in Buttons(h.Window).Where(b => b.DataContext is FoldRow { IsOpen: false })) ((FoldRow)f.DataContext!).IsOpen = true;
                    h.Main.Ask = "";
                    foreach (var t in h.Window.GetVisualDescendants().OfType<TextBox>().Where(t => t.IsEffectivelyVisible && t.Name != "Search" && t.PasswordChar == default && place != "apps")) t.Text = place == "s.general" ? "PC-INTERN 2" : "mars 12";
                    await RoamUiTests.PumpUntil(() => false, 30);
                }
                await GoAsync();
                Assert.True(h.Main.Place == place, $"{place} led to {h.Main.Place}");
                // Each by its name (and which of that name), so it's found again after the page changed.
                var names = Buttons(h.Window).Select(Name).ToList();
                Assert.True(names.Count > 0 || place is "log" or "anywhere" or "about", place + " has nothing to press");
                foreach (var b in Buttons(h.Window).Where(b => string.IsNullOrWhiteSpace(Name(b)))) dead.Add($"{place}: a button without a name ({ToolTip.GetTip(b)}, {string.Join(" ", b.Classes)}, {b.DataContext?.GetType().Name})");
                for (var i = 0; i < names.Count; i++)
                {
                    if (i > 0) await GoAsync();
                    var name = names[i];
                    var now = Buttons(h.Window).Where(b => Name(b) == name).ToList();
                    var nth = names.Take(i).Count(n => n == name);
                    if (nth >= now.Count) { report.Add($"{place}\t{name}\t(gone after another press)"); continue; }
                    var button = now[nth];
                    if (NotHere.Contains(name)) { report.Add($"{place}\t{name}\t(not pressed here)"); continue; }
                    if (button is RadioButton { IsChecked: true } || button.Classes.Contains("selected") || button.Classes.Contains("chosen")) { report.Add($"{place}\t{name}\tit's already chosen"); continue; }
                    var before = State(h);
                    Press(button);
                    await RoamUiTests.PumpUntil(() => State(h) != before, 2500);
                    var did = State(h) != before;
                    report.Add($"{place}\t{name}\t{(did ? h.Main.Place != place ? "opens " + h.Main.Place : "does it here" : "NOTHING")}");
                    if (!did) dead.Add($"{place}: {name}");
                    var steps = 0;
                    while (h.Main.Place != "desk" && steps++ < 6) h.Main.Back();
                    Assert.True(h.Main.IsDesk, $"Back from {place}, {name} never reached the desk: {h.Main.Place}");
                }
            }
        }
        finally
        {
            SpaceActions.Picks = null;
            if (ShotDir is not null) File.WriteAllLines(Path.Combine(ShotDir, "pressed.tsv"), [.. report, "", "DEAD", .. dead]);
        }
        Assert.True(dead.Count == 0, string.Join("\n", dead));
        Assert.True(report.Count > 200, report.Count + " presses");
    }
}
