using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using HIB.Features.Adb;
using HIB.ViewModels;

namespace HIB.FakePhone;

/// <summary>
/// docs/WINDOWS-FEATURES.md, row by row: each is at the place the list says, and can be seen there. The rows that live outside the window
/// (tray, pop-ups, cards, Explorer) didn't move and have their own tests.
/// </summary>
public class DeskFeatureTests
{
    const string Mac = "device:" + DeskHarness.Mac, MacSet = Mac + "#settings", Phone = "device:phone", PhoneSet = "device:phone#settings", Self = "device:self", SelfSet = "device:self#settings", Office = "device:" + DeskHarness.Office;

    /// <summary>Row, place, what's to be seen there.</summary>
    static readonly (int Row, string Place, string[] Seen)[] List =
    [
        (1, "desk", ["Desk", "Notifications", "Apps", "Files", "Assistant", "Settings"]), (2, "desk", ["Galaxy S26 Ultra", "76%"]), (2, Phone, ["Galaxy S26 Ultra", "Connected, battery 76%"]),
        (3, "desk", [DeskHarness.Mac, DeskHarness.Office]), (7, "s.general", ["About H.I.B", "Version "]), (7, "about", ["Version "]),
        (10, Phone, ["Connected, battery 76%"]), (11, Phone, ["Disconnect"]), (11, "s.phone", ["Disconnect the phone"]), (12, "s.phone", ["Its screen on this PC"]), (14, Phone, ["Take a picture"]), (15, Phone, ["Send a file"]),
        (16, Phone, ["Its files"]), (17, Phone, ["Show its notifications on this PC"]), (18, Phone, ["Send clipboard"]), (19, Phone, ["Midnight City", "M83", "Play or pause"]), (20, "desk", ["76%"]), (21, Phone, ["Phone volume", "Mute or unmute"]),
        (22, Phone, ["Open its screen"]), (23, Phone, ["Open an app", "Play its sound here"]), (23, PhoneSet, ["Picture quality and windows"]), (24, Phone, ["Desktop mode"]), (25, Phone, ["Ring phone"]), (25, "s.lock", ["Ring the phone"]),
        (26, Mac, [DeskHarness.Mac, "Connected"]), (27, MacSet, ["Connection"]), (29, Mac, ["Send a file"]), (30, Mac, ["Send clipboard"]), (32, Mac, ["Share mouse and keyboard"]), (33, MacSet, ["Which side it's on", "Where it stands"]), (33, Mac, ["Arrange screens"]),
        (34, MacSet, ["⌘ works as Ctrl"]), (35, Mac, ["Mouse speed there"]), (36, MacSet, ["Scroll speed there", "Turn the wheel around there"]), (37, MacSet, ["It can't click in a few protected windows"]), (39, MacSet, ["Connection"]), (41, Office, ["It comes back by itself"]),
        (42, Self, ["This PC", DeskHarness.Pc]), (43, Self, ["Play phone sound here"]), (43, "s.sound", ["Play the phone's sound on this PC"]), (46, Self, ["Arrange screens"]), (46, "s.computers", ["Arrange screens"]),
        (52, "notifications", ["Your boarding pass", "Are we still on for 7?"]), (53, "notifications", ["2 notifications", "Show every notification"]), (53, "s.messages", ["Group by app"]), (54, "notifications", ["Reply", "Archive"]), (55, "notifications", ["Clear all", "Hide", "Dismiss on phone"]),
        (56, "s.messages", ["Show the phone's notifications on this PC", "Silent ones too", "How long they stay"]), (57, "s.messages", ["Show calls on this PC"]),
        (58, "apps", ["WhatsApp", "Search Apps"]), (59, "apps", ["Chrome"]), (61, "files", ["Send files", "All", "This PC", "MacBook Pro"]), (62, "files", ["Search all your devices"]), (62, Self, ["Files"]), (63, "search", ["Photos", "Files", "Apps", "Contacts", "Search"]),
        (64, "s.files", ["Copy here, paste there", "Pictures too"]), (64, Self, ["Copy here, paste on the phone"]), (65, "clipboard", ["Send"]), (66, "clipboard", ["History"]), (68, "s.files", ["Where files land"]), (69, "s.files", ["Open links I flick here"]),
        (70, "s.files", ["Show my devices when I drag a file"]), (71, "flick", ["Several screens"]), (72, "flick", ["Throw things between your devices", "Drag a landed card"]),
        (74, "s.phone", ["Its screen on this PC", "Connect it by itself"]), (75, "phone", ["Show me how"]), (76, "phone", ["What it did, line by line"]), (77, "s.sound", ["Keep playing on the phone too"]), (78, "webcam", ["Use phone as webcam", "Stop webcam", "Check again"]),
        (79, Phone, ["Live camera"]), (79, "webcam", ["Size", "Frame rate", "Rotate", "Play the phone's microphone on this PC", "Borderless window", "Keep on top", "List cameras"]), (80, "webcam", ["As a camera in other apps", "OBS"]),
        (81, "calls", ["Call", "Search contacts"]), (81, Phone, ["Call someone"]), (82, "calls", ["Current call"]), (83, "calls", ["Hear calls on this PC", "Play call audio now"]), (83, "s.messages", ["Hear calls on this PC"]), (84, "calls", ["Talking", "Phone Link"]),
        (85, "findmy", ["Ring", "Locate", "Lock phone"]), (85, "s.lock", ["Lock the phone"]), (85, Phone, ["Find on map"]), (86, "findmy", ["Last known location", "Open in Maps"]), (87, "findmy", ["Show message"]), (88, "s.lock", ["Over the internet", "Test"]),
        (90, "remote", ["Allow viewing and control"]), (90, Self, ["The phone may see and use this PC"]), (91, "remote", ["Unlock from phone", "Stay reachable when plugged in"]), (92, "remote", ["From anywhere"]),
        (93, "agent", ["What can I do for you?", "Send", "Talk", "New conversation"]), (93, "desk", ["Ask your assistant"]), (94, "agent.memory", ["What it knows about you", "Your rules", "What it does by itself"]), (96, "agent.key", ["Who thinks", "Which one"]), (97, "agent.key", ["Save", "Test", "Remove", "Get a free key", "It speaks its answers", "It stops listening when nobody has talked for"]), (99, "s.assistant", ["Let my assistant use this computer", "Do everything without asking me", "Sending messages, emails and posts", "Placing calls"]), (100, "agent", ["It needs a key"]),
        (219, "s.assistant", ["What it remembers"]), (220, "s.general", ["Follow me"]), (214, "s.general", ["How the desk looks"]), (217, "s.sound", ["Show what plays on the desk"]), (102, "s.general", ["This PC's name", "Rename"]), (102, SelfSet, ["This PC's name"]), (103, "s.general", ["Start without opening the window", "Keep running when I close the window"]), (104, "s.phone", ["Let the phone find this PC"]),
        (105, "s.computers", ["Games keep the mouse", "Lock them together"]), (106, "s.computers", ["The shared monitor follows the mouse"]), (107, "keys", ["Lock to this computer", "Jump left", "Jump right", "Jump up", "Jump down", "Switch the monitor", "Change", "Reset all"]), (107, "s.computers", ["Shortcuts for these"]),
        (108, "s.general", ["H.I.B's own folder"]), (109, "log", ["Listening"]), (110, "about", ["Haitham Hamid"]), (111, "pair", ["Add a phone", "Copy the code as text", "Make the code again"]), (112, "pair", ["Open H.I.B on your phone"]), (113, "pair", ["Ask the phone to connect", "Show the code as text", "on your network"]),
        (114, "pair", ["Start over with a new code"]), (132, "s.messages", ["Copy login codes for me", "Then put back what I had copied"]),
        (133, "picture", ["Sharpness", "How much it may send", "Always on top", "Keep it awake", "Turn its own screen off", "Leave its sound on the phone", "Always open in the same place", "Carry on with the app that's open", "Type with this PC's keyboard as it is", "Size of things in desktop mode"]),
        (134, "s.phone", ["Use the cable when it's plugged in", "Look for it on the network", "Start fresh each time"]),
    ];

    [AvaloniaFact]
    public async Task Every_row_of_the_feature_list_is_where_it_says()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in for adb is a script, and Windows only starts a real adb.exe");
        await using var h = await DeskHarness.StartAsync();
        // A stand-in for the phone's own screen connection, so what needs it shows too.
        var dir = Directory.CreateDirectory(Path.Combine(h.Host.Root, "tools")).FullName;
        foreach (var name in new[] { "adb", "scrcpy" })
        {
            var path = Path.Combine(dir, OperatingSystem.IsWindows() ? name + ".cmd" : name);
            File.WriteAllText(path, "#!/bin/sh\ncase \"$1\" in connect) echo \"connected to $2\";; -s) [ \"$3\" = get-state ] && echo device;; esac\nexit 0\n");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        AdbLocator.Shared.BundledToolsDirectory = dir;
        AdbLocator.Shared.Refresh();
        await h.Features!.Adb.ConnectAsync("192.168.1.33", ["37145"], silent: true);
        Assert.True(h.Features.Adb.IsConnected);

        var missing = new List<string>();
        foreach (var at in List.GroupBy(x => x.Place))
        {
            h.Main.Navigate("desk");
            h.Main.Navigate(at.Key);
            if (h.Main.Place != at.Key) { missing.Add($"no place {at.Key}"); continue; }
            h.Settle(at.Key == Phone ? 220 : 30);
            foreach (var e in h.Window.GetVisualDescendants().OfType<Expander>()) e.IsExpanded = true;
            foreach (var f in h.Window.GetVisualDescendants().OfType<Button>().Select(b => b.DataContext).OfType<FoldRow>().Distinct().ToList()) f.IsOpen = true;
            h.Settle(6);
            var seen = h.Window.GetVisualDescendants().OfType<Control>().Where(c => c.IsVisible && c.GetVisualAncestors().OfType<Control>().All(a => a.IsVisible))
                .SelectMany(c => new[] { AutomationProperties.GetName(c), (c as TextBlock)?.Text, (c as TextBox)?.PlaceholderText, ToolTip.GetTip(c) as string }).Where(t => !string.IsNullOrEmpty(t)).ToList();
            foreach (var (row, place, words) in at)
                foreach (var w in words.Where(w => !seen.Any(t => t!.Contains(w)))) missing.Add($"row {row}: \"{w}\" isn't at {place}");
        }
        Assert.True(missing.Count == 0, string.Join("\n", missing));
    }

    [Fact]
    public void The_list_names_every_row_of_the_window()
    {
        // Not looked for by words: what is drawn, dropped, closed, or only there in a special moment, each with its own test, and the ones outside.
        int[] elsewhere = [4, 5, 6, 8, 9, 13, 28, 31, 38, 40, 44, 45, 47, 48, 49, 50, 51, 60, 67, 73, 89, 95, 98, 101];
        var rows = List.Select(x => x.Row).Concat(elsewhere).Concat(Enumerable.Range(115, 17)).ToHashSet();
        Assert.Empty(Enumerable.Range(1, 134).Where(r => !rows.Contains(r)));
    }
}
