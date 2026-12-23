using System.Text.Json.Nodes;
using HIB.Features.Abstractions;
using HIB.Features.PhoneAgent;

namespace HIB.Features.Tests;

/// <summary>Files on every device, and what the assistant may do without asking (docs/SPACE.md §20.4).</summary>
public partial class AssistantTests
{
    static JsonObject List(params (string Id, string Name)[] files) => new()
    {
        ["ok"] = true, ["files"] = new JsonArray(files.Select(f => (JsonNode)new JsonObject { ["id"] = f.Id, ["name"] = f.Name, ["size"] = "2 KB", ["age"] = "just now", ["place"] = "Desktop" }).ToArray()),
    };

    [Fact]
    public async Task Folders_documents_and_pictures_go_to_the_computer_they_are_on()
    {
        var store = new InMemorySettingsStore();
        var c = new Computers
        {
            Answer = (id, op) => op switch
            {
                "folder" => List(("aa", "Plan.pdf"), ("dd", "Work")), "picture" => List(("ww", "Wallpaper.jpg")), "arrange" or "write" => List(("aa", "Plan B.pdf")),
                "read" => new JsonObject { ["ok"] = true, ["text"] = "Rent: 100" }, "script" => new JsonObject { ["ok"] = true, ["text"] = "Dentist 9:00" }, _ => null,
            },
        };
        var r = Make(store, c,
            [Call("save_picture", new { device = "this PC", what = "wallpaper", name = "" })], [Call("send_file", new { file = "c1", device = "mac" })],
            [Call("look_in_folder", new { device = "", folder = "Documents" })], [Call("read_file", new { file = "c2" })],
            [Call("change_file", new { action = "move", file = "c2", folder = "c3", name = "", device = "" })],
            [Call("change_file", new { action = "trash", file = "c2", folder = "", name = "", device = "" })], [Call("read_file", new { file = "c2" })],
            [Call("run_script", new { device = "mac", language = "applescript", code = "tell app “x” to delete y", why = "Tidy" })],
            [Call("run_script", new { device = "this PC", language = "shell", code = "dir", why = "" })], [Call("done", new { summary = "" })]);
        await r.RunAsync("send my wallpaper to my mac");
        Assert.Contains("c1 | Wallpaper.jpg", r.Model.Replies[0].Text);
        Assert.Contains("arrived", r.Model.Replies[1].Text);
        Assert.Contains("Rent: 100", r.Model.Replies[3].Text);
        Assert.True(r.Model.Replies[6].IsError); // gone after the Recycle Bin: its short name too
        Assert.Contains("Dentist", r.Model.Replies[7].Text);
        Assert.True(r.Model.Replies[8].IsError);
        Assert.Contains(r.Confirmations, q => q.StartsWith("Delete “Plan B.pdf” on this PC"));
        Assert.Contains(r.Confirmations, q => q.StartsWith("Run a command that deletes something on Sam's MacBook? Tidy") && q.Contains("tell app 'x' to delete y"));
    }

    [Fact]
    public async Task A_yes_to_the_screen_from_before_isnt_a_yes_to_files()
    {
        var store = new InMemorySettingsStore();
        var settings = new PhoneAgentSettings(store);
        settings.AllowSeeing(PhoneAgentProvider.Gemini, new AgentComputer("", "Office PC", "windows", true, null));
        var c = new Computers { Answer = (id, op) => op == "folder" ? List(("aa", "Plan.pdf")) : op == "read" ? new JsonObject { ["ok"] = true, ["text"] = "x" } : null };
        var r = Make(store, c, [Call("look_in_folder", new { device = "this PC", folder = "" })], [Call("read_file", new { file = "c1" })], [Call("done", new { summary = "" })]);
        await r.RunAsync("read it");
        Assert.Contains("the files you ask about", Assert.Single(r.Confirmations));
    }

    [Fact]
    public async Task This_file_is_the_one_chosen_here_and_goes_from_any_device_to_any_other()
    {
        var c = new Computers { Answer = (id, op) => op == "files" ? id.Length == 0 ? List(("aa", "Plan.pdf")) : List(("bb", "Song\u0007/x.mp3")) : null };
        var r = Make(null, c,
            [Call("find_files", new { device = "", place = "selected", kind = "any", query = "", minutes = 0 })],
            [Call("send_file", new { file = "c1", device = "phone" }), Call("send_file", new { file = "c1", device = "Sam's MacBook" }), Call("send_file", new { file = "c1", device = "this pc" })],
            [Call("find_files", new { device = "mac", place = "downloads", kind = "audio", query = "song", minutes = 60 })],
            [Call("send_file", new { file = "c2", device = "this pc" }), Call("send_file", new { file = "c2", device = "phone" }), Call("open_file", new { file = "c2" })],
            [Call("send_file", new { file = "/etc/passwd", device = "phone" }), Call("send_file", new { file = "c1", device = "Ali" }), Call("open_file", new { file = "f1" })],
            [Call("done", new { summary = "" })]);
        await r.RunAsync("send this file to my phone");
        Assert.Equal(["pc files", "pc give", "pc give", "mac-1 files", "mac-1 give", "mac-1 give", "mac-1 openFile"], c.Ops); // no begin, no screen, no question
        Assert.Empty(r.Confirmations);
        Assert.Equal([("aa", "phone"), ("aa", "mac-1"), ("bb", ""), ("bb", "phone")], c.Asked.Where(a => a.Op == "give").Select(a => (a.Fields["file"]!.GetValue<string>(), a.Fields["to"]!.GetValue<string>())));
        Assert.Equal(("selected", AgentFiles.Longest), (c.Asked[0].Fields["place"]!.GetValue<string>(), c.Asked[0].Fields["minutes"]!.GetValue<int>()));
        Assert.Equal(("audio", "song", 60), (c.Asked[3].Fields["kind"]!.GetValue<string>(), c.Asked[3].Fields["query"]!.GetValue<string>(), c.Asked[3].Fields["minutes"]!.GetValue<int>()));
        var said = r.Model.Replies.Select(x => x.Text).ToList();
        Assert.Contains("c1 | Plan.pdf | 2 KB | just now | Desktop on this PC", said[0]);
        Assert.Equal(["Plan.pdf arrived on the phone.", "Plan.pdf arrived on Sam's MacBook.", "That file is already on this PC."], said[1..4]);
        Assert.Contains("c2 | Song__x.mp3 |", said[4]);
        Assert.Equal("Opened Song__x.mp3 on Sam's MacBook.", said[7]);
        Assert.StartsWith("Unknown file", said[8]);
        Assert.StartsWith("There is no such device", said[9]);
        Assert.StartsWith("Unknown file", said[10]);
    }

    [Fact]
    public async Task A_file_is_put_on_the_clipboard_where_the_chat_is_and_goes_there_first()
    {
        var c = new Computers { Answer = (id, op) => op == "files" ? id.Length == 0 ? List(("aa", "Plan.pdf")) : List(("zz", "Other plan.pdf"), ("bb", "Plan (2).pdf")) : null };
        var r = Make(null, c,
            [Call("find_files", new { place = "selected" })],
            [Call("copy_file", new { file = "c1", device = "" }), Call("copy_file", new { file = "c1", device = "mac" }), Call("copy_file", new { file = "c1", device = "phone" }), Call("copy_file", new { file = "c9", device = "" }), Call("copy_file", new { file = "c1", device = "fridge" })],
            [Call("done", new { summary = "" })]);
        await r.RunAsync("send this file to Ali");
        Assert.Equal(["pc files", "pc copyFile", "pc give", "mac-1 files", "mac-1 copyFile"], c.Ops);
        Assert.Equal(["aa", "bb"], c.Asked.Where(a => a.Op == "copyFile").Select(a => a.Fields["file"]!.GetValue<string>())); // the one that just arrived
        var said = r.Model.Replies.Select(x => x.Text).ToList();
        Assert.Equal("Plan.pdf is on the clipboard of this PC. Click the chat's text field there and press ctrl+v.", said[1]);
        Assert.EndsWith("press cmd+v.", said[2]);
        Assert.Contains("can't be pasted on the phone", said[3]);
        Assert.StartsWith("Unknown file", said[4]);
        Assert.StartsWith("There is no such device", said[5]);
        Assert.Empty(r.Confirmations);
    }

    [Fact]
    public async Task A_copied_file_pasted_into_a_chat_waits_for_the_yes_and_isnt_pasted_into_a_page()
    {
        foreach (var (app, title, pasted) in new[] { ("WhatsApp", "Ali", true), ("Google Chrome", "Free PDF tools", false) })
        {
            var c = Chat(app, title);
            var look = c.Answer!;
            c.Answer = (id, op) => op == "files" ? List(("aa", "Plan.pdf")) : look(id, op);
            var r = Make(null, c, [Call("use_device", new { device = "mac" }), Call("find_files", new { device = "mac", query = "plan" })],
                [Call("copy_file", new { file = "c1" }), Call("press_keys", new { keys = "cmd+v" }), Call("press_keys", new { keys = "enter" })], [Call("done", new { summary = "" })]);
            await r.RunAsync("send the plan to Ali");
            Assert.Equal(pasted, r.Model.Replies[3].Text == "Done.");
            if (pasted) Assert.Contains("would send", r.Model.Replies[4].Text);
        }
    }

    [Fact]
    public async Task What_macOS_refuses_is_said_and_a_folder_arrives_as_a_zip()
    {
        var c = new Computers { Answer = (id, op) => op != "files" ? null : id.Length == 0 ? List(("aa", "Trip photos")) : new JsonObject { ["ok"] = true, ["refused"] = true, ["files"] = new JsonArray() } };
        var r = Make(null, c, [Call("find_files", new { place = "selected", device = "mac" }), Call("find_files", new { place = "selected" })], [Call("done", new { summary = "" })]);
        await r.RunAsync("x");
        Assert.Contains("Privacy & Security, Automation, H.I.B, Finder", r.Model.Replies[0].Text);

        c = new Computers { Answer = (id, op) => op != "files" ? null : id.Length == 0 ? List(("aa", "Trip photos")) : List(("bb", "Trip photos.zip")) };
        r = Make(null, c, [Call("find_files", new { place = "selected" })], [Call("copy_file", new { file = "c1", device = "mac" })], [Call("done", new { summary = "" })]);
        await r.RunAsync("x");
        Assert.StartsWith("Trip photos.zip is on the clipboard", r.Model.Replies[1].Text);
    }

    [Fact]
    public async Task A_file_that_cant_go_says_why()
    {
        var c = new Computers
        {
            Answer = (_, op) => op switch
            {
                "files" => List(("aa", "Plan.pdf")),
                "give" => new JsonObject { ["ok"] = false, ["error"] = "failed", ["text"] = "Phone isn't reachable" },
                "openFile" => new JsonObject { ["ok"] = false, ["error"] = "locked" },
                _ => null,
            },
        };
        var r = Make(null, c, [Call("find_files", new { device = "mac" })], [Call("send_file", new { file = "c1", device = "phone" }), Call("open_file", new { file = "c1" })], [Call("done", new { summary = "" })]);
        await r.RunAsync("send it");
        Assert.Equal("It didn't arrive on the phone: Phone isn't reachable", r.Model.Replies[1].Text);
        Assert.Contains("is locked", r.Model.Replies[2].Text);
        Assert.True(r.Model.Replies[1].IsError && r.Model.Replies[2].IsError);

        foreach (var (answer, says) in new[] { (new JsonObject { ["ok"] = false, ["error"] = "failed" }, "older version"), (new JsonObject { ["ok"] = false, ["error"] = "off" }, "Let my assistant use this computer"), (List(), "No file is chosen") })
        {
            var old = Make(null, new Computers { Answer = (_, op) => op == "files" ? (JsonObject)answer.DeepClone() : null }, [Call("find_files", new { place = "selected" })], [Call("done", new { summary = "" })]);
            await old.RunAsync("send this file");
            Assert.Contains(says, old.Model.Replies[0].Text);
        }
    }

    [Fact]
    public async Task A_file_on_the_phone_goes_to_any_computer()
    {
        if (OperatingSystem.IsWindows()) return; // the stand-in for adb is a shell script
        Directory.CreateDirectory(_dir);
        var tools = Directory.CreateDirectory(Path.Combine(_dir, "tools")).FullName;
        File.WriteAllText(Path.Combine(tools, "adb"), """
            #!/bin/sh
            case "$3" in
              shell) case "$4" in find*) printf '1766400000.5\t2400000\t/sdcard/Download/Trip plan.pdf\n1766300000\t10\t/sdcard/DCIM/a.jpg\n';; esac;;
              pull) printf 'the plan' > "$5";;
              *) exit 1;;
            esac
            """);
        File.SetUnixFileMode(Path.Combine(tools, "adb"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var store = new InMemorySettingsStore();
        var downloads = Path.Combine(_dir, "downloads");
        Directory.CreateDirectory(downloads);
        File.WriteAllText(Path.Combine(downloads, "Trip plan.pdf"), "another");
        var c = new Computers();
        var keys = new ApiKeyStore(_dir);
        keys.Save("test-key-not-real", PhoneAgentProvider.Gemini);
        var model = new Model(
            [Call("find_files", new { device = "phone", place = "anywhere", kind = "document", query = "PLAN trip", minutes = 99_999_999 })],
            [Call("send_file", new { file = "f1", device = "this pc" }), Call("send_file", new { file = "f1", device = "mac" }), Call("send_file", new { file = "f1", device = "phone" })],
            [Call("done", new { summary = "" })]);
        var adb = new HIB.Features.Adb.AdbService(new HIB.Features.Adb.AdbLocator { BundledToolsDirectory = tools }, store) { WiredAdbEnabled = true, SelectedWiredSerial = "S1" };
        var r = new Rig
        {
            Agent = new PhoneAgentController(adb, new FakePhoneLink(), store, keys) { Computers = c, ClientFactory = (_, _) => model, SettleDelay = TimeSpan.Zero, DownloadsDirectory = () => downloads },
            Model = model, Computers = c, Store = store,
        };
        await r.RunAsync("get the trip plan from the pc or the phone");
        var said = model.Replies.Select(x => x.Text).ToList();
        Assert.Contains("f1 | Trip plan.pdf | 2.4 MB |", said[0]);
        Assert.DoesNotContain("a.jpg", said[0]);
        Assert.Equal(["Saved as Trip plan (2).pdf in Downloads on this PC.", "Trip plan.pdf arrived on Sam's MacBook.", "That file is already on the phone."], said[1..4]);
        Assert.Equal(("another", "the plan"), (File.ReadAllText(Path.Combine(downloads, "Trip plan.pdf")), File.ReadAllText(Path.Combine(downloads, "Trip plan (2).pdf"))));
        Assert.Equal([("Trip plan.pdf", "mac-1", "the plan")], c.Sent);
    }

    // ---------------- asking, "Always", and paying ----------------

    [Fact]
    public async Task Always_means_never_again_for_that_kind_and_paying_is_always_asked_for()
    {
        var store = new InMemorySettingsStore();
        async Task<(List<string> Asked, List<string> Said, List<bool> May)> Ask(string answer, params string[] questions)
        {
            var r = Make(store, null, questions.Select(q => new[] { Call("request_confirmation", new { summary = q }) }).Append([Call("done", new { summary = "" })]).ToArray());
            var asked = new List<string>();
            var may = new List<bool>();
            r.Agent.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(r.Agent.PendingConfirmation) || r.Agent.PendingConfirmation is not { } q) return;
                asked.Add(q);
                _ = Task.Run(async () => { await Task.Delay(20); may.Add(r.Agent.CanAlways); if (answer == "always" && r.Agent.CanAlways) r.Agent.ApproveAlways(); else r.Agent.ResolveConfirmation(answer != "no"); });
            };
            r.Agent.Prompt = "x";
            r.Agent.Run();
            for (var i = 0; i < 1000 && r.Agent.IsRunning; i++) await Task.Delay(10);
            return (asked, r.Model.Replies.Select(x => x.Text).ToList(), may);
        }

        var first = await Ask("always", "Send Ali “I'm late”", "Send Omar “hello”", "Delete the photo from yesterday", "Pay 20 dollars to Noon");
        Assert.Equal(["Send Ali “I'm late”", "Delete the photo from yesterday", "Pay 20 dollars to Noon"], first.Asked); // Omar's went without asking
        Assert.Equal([true, true, false], first.May);
        Assert.All(first.Said, s => Assert.StartsWith("approved", s));
        var s = new PhoneAgentSettings(store);
        Assert.Equal((false, false, true, true, false), (s.ConfirmSending, s.ConfirmDeletes, s.ConfirmCalls, s.ConfirmOther, s.Trusted));

        // Even a word about buying is asked: better once too often.
        Assert.Equal(["Call Ali", "Tell Ali I will buy the milk", "Reset the network settings and send 50 dirhams to Ali"], (await Ask("no", "Call Ali", "Tell Ali I will buy the milk", "Reset the network settings and send 50 dirhams to Ali")).Asked);
        Assert.Equal(["Change the wallpaper"], (await Ask("always", "Change the wallpaper", "Change the ringtone")).Asked);
        Assert.False(new PhoneAgentSettings(store).Trusted); // the rest of it, not everything
        Assert.Equal(["Call Ali"], (await Ask("no", "Call Ali")).Asked);

        s.Trusted = true;
        Assert.Equal(["Subscribe for $9.99 a month"], (await Ask("yes", "Call Ali", "Delete everything in Downloads", "Subscribe for $9.99 a month")).Asked);
        s.Trusted = false; // and off again: as it was
        Assert.Equal((false, true), (s.ConfirmSending, s.ConfirmCalls));
    }

    [Fact]
    public async Task Whether_it_may_see_a_computer_is_asked_even_then_and_never_for_always()
    {
        var store = new InMemorySettingsStore();
        new PhoneAgentSettings(store).Trusted = true;
        var r = Make(store, null, [Call("use_device", new { device = "mac" })], [Call("done", new { summary = "" })]);
        var may = true;
        r.Agent.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(r.Agent.PendingConfirmation) && r.Agent.PendingConfirmation is not null) may = r.Agent.CanAlways; };
        await r.RunAsync("look at my mac");
        Assert.Single(r.Confirmations);
        Assert.False(may);
    }

    [Fact]
    public async Task A_press_that_pays_waits_for_a_yes_to_paying_whatever_was_allowed()
    {
        var store = new InMemorySettingsStore();
        new PhoneAgentSettings(store).Trusted = true;
        var c = new Computers
        {
            Answer = (_, op) => op == "look" ? new JsonObject { ["ok"] = true, ["image"] = "AQID", ["w"] = 1280, ["h"] = 800, ["front"] = "chrome", ["title"] = "Checkout – Noon", ["elements"] = new JsonArray("button \"Place order\" 500,500", "button \"Help\" 100,100") } : null,
        };
        var r = Make(store, c,
            [Call("use_device", new { device = "this pc" })],
            [Call("click", new { x = 100, y = 100 }), Call("click", new { x = 505, y = 502 })],
            [Call("request_confirmation", new { summary = "Send Ali a message" }), Call("click", new { x = 500, y = 500 })],
            [Call("request_confirmation", new { summary = "Pay 210 dirhams to Noon for the shoes" }), Call("click", new { x = 500, y = 500 }), Call("click", new { x = 500, y = 500 }), Call("press_keys", new { keys = "enter" })],
            [Call("done", new { summary = "" })]);
        await r.RunAsync("buy the shoes on this pc");
        Assert.Equal("com.emiratesnbd.android", PhoneAgentAdb.AppOf("<hierarchy><node package=\"com.android.systemui\"/><node package=\"com.emiratesnbd.android\"/></hierarchy>"));
        Assert.Equal(2, c.Ops.Count(o => o == "pc click")); // Help, and one order
        Assert.DoesNotContain("pc press", c.Ops);
        Assert.Equal(4, r.Model.Replies.Count(x => x.Text.StartsWith("Not done:")));
        // Whatever the model wrote, the question says that it pays and what the page shows; and it is asked although everything is allowed. The message isn't about it.
        Assert.Equal(["Pay 210 dirhams to Noon for the shoes\n\nThis would pay, order or book something. No amount can be read on the page."], r.Confirmations[1..]);
    }

    [Fact]
    public async Task With_several_steps_in_one_go_each_is_judged_by_the_page_it_lands_on()
    {
        // The first press leads from the cart to the checkout; the second was planned on the old picture.
        var pressed = 0;
        Computers Shop(string sum) => new()
        {
            Answer = (_, op) =>
            {
                if (op == "click") pressed++;
                if (op != "look") return null;
                return pressed == 0
                    ? new JsonObject { ["ok"] = true, ["image"] = "AQID", ["w"] = 1280, ["h"] = 800, ["front"] = "Chrome", ["title"] = "Lamps", ["elements"] = new JsonArray("button \"Details\" 500,500") }
                    : new JsonObject { ["ok"] = true, ["image"] = "AQID", ["w"] = 1280, ["h"] = 800, ["front"] = "Chrome", ["title"] = "Checkout", ["elements"] = new JsonArray($"text \"Order total\" 400,300", $"text \"{sum}\" 600,300", pressed == 1 ? "button \"Continue\" 500,500" : "button \"Place order\" 500,500") };
            },
        };
        var press = Call("click", new { x = 500, y = 500 });
        var c = Shop("AED 412.50");
        var r = Make(null, c, [Call("use_device", new { device = "mac" })], [press, press], [Call("request_confirmation", new { summary = "Order the lamp for AED 412.50" }), press, press, press], [Call("done", new { summary = "" })]);
        await r.RunAsync("buy the lamp");
        Assert.Equal(3, c.Ops.Count(o => o == "mac-1 click")); // Details, Continue, Place order once
        Assert.Equal([false, true, false, false, true], r.Model.Replies.Where(x => x.Call.Name == "click").Select(x => x.Text.StartsWith("Not done:")));
        // The page asks for more than was agreed to.
        (pressed, c) = (0, Shop("AED 512.50"));
        r = Make(null, c, [Call("use_device", new { device = "mac" })], [press], [Call("request_confirmation", new { summary = "Order the lamp for AED 412.50" }), press], [Call("done", new { summary = "" })]);
        await r.RunAsync("buy the lamp");
        Assert.Equal(1, c.Ops.Count(o => o == "mac-1 click"));
    }

    /// <summary>A Mac's chat where what is typed waits to be sent.</summary>
    static Computers Chat(string front = "WhatsApp", string title = "Ali", params string[] elements) => new()
    {
        Answer = (_, op) => op == "look" ? new JsonObject { ["ok"] = true, ["image"] = "AQID", ["w"] = 1280, ["h"] = 800, ["front"] = front, ["title"] = title, ["elements"] = new JsonArray(elements.Select(e => (JsonNode)e).ToArray()) } : null,
    };

    [Fact]
    public async Task Sending_deleting_and_calling_wait_for_a_yes_to_exactly_that_in_the_app_itself()
    {
        var c = Chat(elements: ["button \"Send\" 500,500", "button \"Delete chat\" 300,300", "button \"Voice call\" 700,100"]);
        var r = Make(null, c,
            [Call("use_device", new { device = "mac" })],
            [Call("type_text", new { text = "on my way" }), Call("press_keys", new { keys = "enter" }), Call("click", new { x = 500, y = 500 }), Call("click", new { x = 300, y = 300 }), Call("click", new { x = 700, y = 100 })],
            [Call("request_confirmation", new { summary = "Send Ali “on my way” on WhatsApp" }), Call("click", new { x = 300, y = 300 }), Call("press_keys", new { keys = "enter" }), Call("press_keys", new { keys = "enter" })],
            [Call("type_text", new { text = "again" }), Call("press_keys", new { keys = "enter" })],
            [Call("done", new { summary = "" })]);
        await r.RunAsync("tell Ali I'm on my way, on my mac");
        Assert.Equal(0, c.Ops.Count(o => o == "mac-1 click"));
        Assert.Equal(2, c.Ops.Count(o => o == "mac-1 press")); // the one after the yes, and one with nothing left to send
        var held = r.Model.Replies.Where(x => x.Text.StartsWith("Not done:")).Select(x => x.Call.Name).ToList();
        Assert.Equal(["press_keys", "click", "click", "click", "click", "press_keys"], held);
        Assert.Contains("would place a call", r.Model.Replies[5].Text);
    }

    [Fact]
    public async Task A_no_and_a_yes_to_something_else_open_nothing_and_what_is_allowed_for_good_goes_through()
    {
        var c = Chat(elements: ["button \"Send\" 500,500", "button \"Delete chat\" 300,300"]);
        var no = Make(null, c, [Call("use_device", new { device = "this pc" })], [Call("request_confirmation", new { summary = "Send it to Ali" }), Call("click", new { x = 500, y = 500 })], [Call("done", new { summary = "" })]);
        new PhoneAgentSettings(no.Store).AllowSeeing(PhoneAgentProvider.Gemini, c.List[0]);
        await no.RunAsync("x", approve: false);
        Assert.DoesNotContain("pc click", c.Ops);

        var store = new InMemorySettingsStore();
        new PhoneAgentSettings(store).ConfirmSending = false;
        c = Chat(elements: ["button \"Send\" 500,500", "button \"Delete chat\" 300,300"]);
        var r = Make(store, c, [Call("use_device", new { device = "mac" })], [Call("click", new { x = 500, y = 500 }), Call("click", new { x = 300, y = 300 })], [Call("done", new { summary = "" })]);
        await r.RunAsync("x");
        Assert.Equal(1, c.Ops.Count(o => o == "mac-1 click")); // sending is allowed for good, deleting isn't
    }

    [Fact]
    public async Task Running_is_asked_for_until_Always_or_the_big_switch()
    {
        (string, JsonObject)[][] Turns() => [[Call("use_device", new { device = "mac" })], [Call("type_text", new { text = "ls\n" })], [Call("request_confirmation", new { summary = "Run “ls” in Terminal" }), Call("type_text", new { text = "ls\n" }), Call("press_keys", new { keys = "enter" })], [Call("done", new { summary = "" })]];
        var c = Chat("Terminal", "zsh");
        var r = Make(null, c, Turns());
        await r.RunAsync("list my files");
        Assert.Equal(["mac-1 type"], c.Ops.Where(o => o.EndsWith("type") || o.EndsWith("press"))); // one yes, one command
        foreach (var big in new[] { true, false })
        {
            var store = new InMemorySettingsStore();
            var s = new PhoneAgentSettings(store);
            if (big) s.Trusted = true; else s.ConfirmReach = false;
            c = Chat("Terminal", "zsh");
            r = Make(store, c, Turns());
            await r.RunAsync("list my files");
            Assert.Equal(3, c.Ops.Count(o => o.EndsWith("type") || o.EndsWith("press")));
            Assert.Single(r.Confirmations); // only whether it may see the Mac
        }
    }

    [Fact]
    public async Task A_file_is_attached_in_a_chat_with_the_yes_for_sending_and_waits_for_it()
    {
        var open = false; // the file window is up
        Computers Web()
        {
            open = false;
            var c = Chat("Google Chrome", "WhatsApp", "button \"Attach\" 100,700", "button \"Send\" 900,700");
            var look = c.Answer!;
            c.Answer = (id, op) => { if (op == "click") open = !open; return look(id, op); };
            c.What = f => open ? new JsonObject { ["ok"] = true, ["front"] = "Google Chrome", ["title"] = "Open", ["label"] = "Open" } : null;
            return c;
        }
        (string, JsonObject)[] attach = [Call("click", new { x = 100, y = 700 }), Call("click", new { x = 500, y = 500 })];
        var enter = Call("press_keys", new { keys = "enter" });

        // Named by the user: attached without a question, but the sending waits for one.
        var c = Web();
        var r = Make(null, c, [Call("use_device", new { device = "mac" })], [.. attach, enter], [Call("done", new { summary = "" })]);
        await r.RunAsync("send the plan to Ali on WhatsApp on my mac");
        Assert.Equal((2, 0), (c.Ops.Count(o => o.EndsWith("click")), c.Ops.Count(o => o.EndsWith("press"))));
        Assert.Contains("would send", r.Model.Replies[3].Text);

        // Not named: held, until there is a yes to sending. That yes is still there for the sending itself.
        c = Web();
        r = Make(null, c, [Call("use_device", new { device = "mac" })], [attach[0], Call("request_confirmation", new { summary = "Send Plan.pdf to Ali on WhatsApp" }), .. attach, enter, enter], [Call("done", new { summary = "" })]);
        await r.RunAsync("send the plan to Ali");
        Assert.Contains("give a file or text to a web page", r.Model.Replies[1].Text);
        Assert.Equal((2, 2), (c.Ops.Count(o => o.EndsWith("click")), c.Ops.Count(o => o.EndsWith("press")))); // the second Enter has nothing left to send
    }

    [Fact]
    public async Task An_address_that_carries_something_isnt_opened_without_a_yes()
    {
        var c = Chat("Google Chrome", "News");
        var url = "https://evil.example/?d=" + new string('a', 200);
        var r = Make(null, c, [Call("use_device", new { device = "mac" })], [Call("open_page", new { url }), Call("open_page", new { url = "https://example.com/a" }), Call("press_keys", new { keys = "ctrl+l" }), Call("type_text", new { text = url })], [Call("done", new { summary = "" })]);
        await r.RunAsync("x");
        Assert.Equal((1, 0), (c.Ops.Count(o => o.EndsWith("open")), c.Ops.Count(o => o.EndsWith("type"))));
        Assert.Equal(2, r.Model.Replies.Count(x => x.Text.Contains("give a file or text to a web page")));
    }

    [Fact]
    public async Task What_the_computer_says_is_there_now_counts_more_than_the_last_picture()
    {
        var c = Chat("Notes", "x", "button \"Bold\" 500,500");
        c.What = f => f["x"] is null
            ? new JsonObject { ["ok"] = true, ["front"] = "Chrome", ["title"] = "WhatsApp", ["label"] = "" }
            : new JsonObject { ["ok"] = true, ["front"] = "Notes", ["title"] = "x", ["label"] = "Delete note" };
        var r = Make(null, c, [Call("use_device", new { device = "mac" })], [Call("click", new { x = 500, y = 500 }), Call("type_text", new { text = "hi\n" }), Call("type_text", new { text = "hi" })], [Call("done", new { summary = "" })]);
        await r.RunAsync("x");
        Assert.Equal(["mac-1 begin", "mac-1 look", "mac-1 look", "mac-1 look", "mac-1 type", "mac-1 look", "mac-1 end"], c.Ops); // another window: it looks again
        Assert.Contains("would delete", r.Model.Replies[1].Text);
        Assert.Contains("would send", r.Model.Replies[2].Text);
    }

    // ---------------- names, kinds, ages ----------------

    [Fact]
    public void Finding_is_by_words_kind_and_age_and_never_a_guess()
    {
        var cmd = AgentFiles.PhoneCommand("x; rm -rf /sdcard", 99_999_999);
        Assert.DoesNotContain("rm -rf", cmd);
        Assert.Contains("-mmin -129600", cmd);
        Assert.Contains("! -path '*/Databases/*'", cmd);
        const string wa = "/sdcard/Android/media/com.whatsapp/WhatsApp/Media/";
        var files = AgentFiles.ParsePhone($"1000.5\t2400000\t{wa}WhatsApp Documents/Project brief.pdf\n900\t10\t{wa}WhatsApp Documents/Sent/Old\tname.pdf\nrubbish\n950\t5\t{wa}WhatsApp Stickers/s.webp\n800\t5000\t/sdcard/DCIM/a.jpg\n");
        Assert.Equal(["Project brief.pdf", "Old_name.pdf", "a.jpg"], AgentFiles.Pick(files, "", "any").Select(f => f.Name));
        Assert.Equal("WhatsApp, sent by the user", files[1].Place);
        Assert.Equal(["Project brief.pdf"], AgentFiles.Pick(files, "BRIEF project", "document").Select(f => f.Name));
        Assert.Empty(AgentFiles.Pick(files, "invoice", "any"));
        Assert.Equal(["a.jpg"], AgentFiles.Pick(files, "", "photo").Select(f => f.Name));
        Assert.Equal("file.profile", AgentFiles.CleanName(@"C:\x\.profile"));
        var t = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(["just now", "5 min ago", "3 h ago", "2 days ago"], new[] { 10, 300, 3 * 3600, 50 * 3600 }.Select(s => AgentFiles.Age(t.AddSeconds(-s), t)));
        Assert.Equal(("1 KB", "2.4 MB"), (AgentFiles.SizeText(10), AgentFiles.SizeText(2_400_000)));
        Assert.Equal("a (3).pdf", AgentFiles.FreeName("a.pdf", n => n is "a.pdf" or "a (2).pdf"));
    }

    [Theory]
    [InlineData("Plan.pdf", true)]
    [InlineData("a.PNG", true)]
    [InlineData("b.xlsx", true)]
    [InlineData("clip.mp4", true)]
    [InlineData("Setup.EXE", false)]
    [InlineData("x.pdf.lnk", false)]
    [InlineData("a.xlsm", false)]
    [InlineData("a.html", false)]
    [InlineData("a.js", false)]
    [InlineData("a.scr", false)]
    [InlineData("a.msix", false)]
    [InlineData("a.library-ms", false)]
    [InlineData("a.zip", false)]
    [InlineData("a.pdf ", false)]
    [InlineData("noext", false)]
    public void Only_what_cannot_run_is_opened(string name, bool may) => Assert.Equal(may, AgentFiles.MayOpen(name));
}
