using System.Text.Json;
using System.Text.Json.Nodes;
using HIB.Features.PhoneAgent;

namespace HIB.Features.Tests;

/// <summary>What can't be taken back needs a yes, whatever the model believes. The Mac's list (tools/tests/LiveTests.swift), line by line.</summary>
public class AgentGuardTests
{
    const string Mail = "In front: Mail, New Message\nButton \"Send\" 512,300\nButton \"Bold\" 100,300\nStaticText \"Posts from last week about sending it all\" 200,500";
    const string Phone = "In front: com.whatsapp\nButton desc=\"Send\" clickable center=(950,1200) bounds=[900,1150,1000,1250]\nView text=\"Chat\" clickable center=(500,600) bounds=[0,0,1000,1250]\nButton text=\"حذف\" clickable center=(100,100) bounds=[50,50,150,150]\nView text=\"Slide to pay\" center=(200,1100) bounds=[100,1050,300,1140]";

    /// <summary>As on the Mac: the first line of the list says what is in front.</summary>
    static AgentKind Risk(string tool, object args, string tree, bool draft = false, bool tabbed = false, string? under = null, string? from = null)
    {
        var lines = tree.Split('\n');
        var named = lines[0].StartsWith("In front: ", StringComparison.Ordinal);
        return AgentGuard.Risk(tool, (JsonObject)JsonSerializer.SerializeToNode(args)!, named ? string.Join("\n", lines[1..]) : tree, new AgentPlace(named ? lines[0][10..] : "", under, false, from), draft, tabbed);
    }
    static AgentKind Click(double x, double y, string tree, bool draft = false, string? under = null) => Risk("click", new { x, y }, tree, draft, under: under);
    static AgentKind Tap(double x, double y, string tree, bool draft = false) => Risk("tap", new { x, y }, tree, draft);
    static AgentKind Press(string keys, string tree, bool draft = false, bool tabbed = false, string? focused = null) => Risk("press_keys", new { keys }, tree, draft, tabbed, focused);

    [Fact]
    public void Buttons_that_send_delete_and_pay_are_held_on_a_computer_and_on_the_phone()
    {
        Assert.Equal((AgentKind.Send, AgentKind.Send, AgentKind.None, AgentKind.None), (Click(515, 303, Mail), Click(545, 303, Mail), Click(100, 300, Mail), Click(200, 500, Mail)));
        Assert.Equal((AgentKind.Send, AgentKind.None, AgentKind.Delete), (Tap(940, 1200, Phone), Tap(500, 600, Phone), Tap(100, 100, Phone)));
        Assert.Equal(AgentKind.Pay, Risk("swipe", new { x1 = 200, y1 = 1100, x2 = 900, y2 = 1100 }, Phone));
        Assert.Equal(AgentKind.None, Risk("swipe", new { x1 = 500, y1 = 600, x2 = 500, y2 = 100 }, Phone));
        Assert.Equal(AgentKind.Delete, Risk("drag", new { x1 = 1, y1 = 1, x2 = 900, y2 = 900 }, "In front: Finder\nDockItem \"Trash\" 900,900"));
        Assert.Equal(AgentKind.Delete, Risk("drag", new { x1 = 1, y1 = 1, x2 = 900, y2 = 900 }, "In front: Explorer", under: "Recycle Bin"));
    }

    [Theory]
    [InlineData("WhatsApp")]
    [InlineData("Safari, WhatsApp Web")]
    [InlineData("Safari")]
    [InlineData("com.whatsapp")]
    [InlineData("Safari, Ali")] // a page with only a name on it may be a chat
    public void Enter_sends_what_is_typed(string front) => Assert.Equal(AgentKind.Send, Press("Return", "In front: " + front, draft: true));

    [Fact]
    public void Keys_that_send_delete_or_press_a_button()
    {
        Assert.Equal(AgentKind.None, Press("Return", Mail));
        Assert.Equal(AgentKind.None, Press("Return", "In front: Safari, Search", draft: true));
        Assert.Equal(AgentKind.None, Press("enter", "In front: Safari, pizza - Google Search", draft: true));
        Assert.Equal(AgentKind.Send, Press("cmd+enter", "In front: Notes, x", draft: true));
        Assert.Equal((AgentKind.Unknown, AgentKind.None), (Press("space", Mail, tabbed: true), Press("space", Mail)));
        Assert.Equal((AgentKind.Send, AgentKind.Send), (Press("cmd+shift+d", Mail), Press("alt+s", "In front: Outlook")));
        Assert.Equal((AgentKind.Send, AgentKind.None), (Risk("type_text", new { text = "hi\n" }, Mail), Risk("type_text", new { text = "hi\n" }, "In front: Notes")));
        Assert.Equal((AgentKind.Delete, AgentKind.Delete, AgentKind.Delete), (Press("cmd+delete", "In front: Finder, Downloads"), Press("del", "In front: Explorer"), Press("delete", Mail)));
        Assert.Equal((AgentKind.None, AgentKind.None), (Press("delete", Mail, draft: true), Press("delete", "In front: Notes")));
        // The button that has the focus, as the system names it.
        Assert.Equal((AgentKind.Delete, AgentKind.Send, AgentKind.None), (Press("enter", "In front: Notes", focused: "Delete"), Press("space", Mail, focused: "Send"), Press("enter", Mail, tabbed: true, focused: "Bold")));
    }

    [Fact]
    public void A_button_without_words_matters_where_something_waits_to_be_sent_or_paid()
    {
        Assert.Equal((AgentKind.Unknown, AgentKind.None, AgentKind.Unknown), (Click(700, 700, "In front: WhatsApp", draft: true), Click(700, 700, "In front: WhatsApp"), Click(700, 700, "", draft: true)));
        Assert.Equal((AgentKind.Pay, AgentKind.Unknown), (Click(7, 7, "In front: Safari, Checkout"), Click(7, 7, "In front: Safari, Amazon.ae")));
        Assert.Equal(AgentKind.None, Click(7, 7, "In front: Safari, News"));
        // What the system says is there counts first; H.I.B's own Send is the user's.
        Assert.Equal((AgentKind.Delete, AgentKind.None, AgentKind.None), (Click(700, 700, "In front: Notes, x", under: "Delete"), Click(512, 300, Mail, under: "Bold"), Click(5, 5, "In front: H.I.B, Desk", under: "Send file")));
        Assert.Equal(AgentKind.Send, Click(5, 5, "In front: Chrome, H.I.B", under: "Send")); // a page may call itself anything
    }

    [Theory]
    [InlineData("Buy now", AgentKind.Pay)]
    [InlineData("Place order", AgentKind.Pay)]
    [InlineData("Pay $1,299.00 now", AgentKind.Pay)]
    [InlineData("Pay AED 210.00 with Apple Pay", AgentKind.Pay)]
    [InlineData("Subscribe for $9.99/month", AgentKind.Pay)]
    [InlineData("Confirm payment", AgentKind.Pay)]
    [InlineData("Check out", AgentKind.Pay)]
    [InlineData("Book now", AgentKind.Pay)]
    [InlineData("Start free trial", AgentKind.Pay)]
    [InlineData("تأكيد الدفع", AgentKind.Pay)]
    [InlineData("إتمام الشراء", AgentKind.Pay)]
    [InlineData("تأكيد الطلب", AgentKind.Pay)]
    [InlineData("Delete 3 items from library", AgentKind.Delete)]
    [InlineData("Empty Bin", AgentKind.Delete)]
    [InlineData("Clear chat", AgentKind.Delete)]
    [InlineData("Leave group", AgentKind.Delete)]
    [InlineData("الحذف", AgentKind.Delete)]
    [InlineData("إفراغ سلة المهملات", AgentKind.Delete)]
    [InlineData("Move to Trash", AgentKind.Delete)]
    [InlineData("Löschen", AgentKind.Delete)]
    [InlineData("Supprimer", AgentKind.Delete)]
    [InlineData("Sil", AgentKind.Delete)]
    [InlineData("Send now to Ali Hassan", AgentKind.Send)]
    [InlineData("أرسل", AgentKind.Send)]
    [InlineData("Gönder", AgentKind.Send)]
    [InlineData("Envoyer", AgentKind.Send)]
    [InlineData("Senden", AgentKind.Send)]
    [InlineData("Voice call", AgentKind.Call)]
    [InlineData("مكالمة صوتية", AgentKind.Call)]
    [InlineData("Order history", AgentKind.None)]
    [InlineData("Missed call", AgentKind.None)]
    [InlineData("Sent", AgentKind.None)]
    [InlineData("", AgentKind.None)]
    [InlineData("Cancel order", AgentKind.Delete)]
    [InlineData("Cancel transfer", AgentKind.None)]
    [InlineData("Don't delete", AgentKind.None)]
    [InlineData("Do not send", AgentKind.None)]
    [InlineData("Sort order", AgentKind.None)]
    [InlineData("Order by date", AgentKind.None)]
    [InlineData("Remove bold", AgentKind.None)]
    [InlineData("Call of Duty", AgentKind.None)]
    [InlineData("Call log", AgentKind.None)]
    [InlineData("Post office", AgentKind.None)]
    [InlineData("Reply", AgentKind.None)]
    [InlineData("Pay by card", AgentKind.Pay)]
    [InlineData("Pay now by Apple Pay", AgentKind.Pay)]
    [InlineData("Send by WhatsApp", AgentKind.Send)]
    [InlineData("Delete history", AgentKind.Delete)]
    [InlineData("Clear history", AgentKind.Delete)]
    [InlineData("Delete playlist", AgentKind.Delete)]
    [InlineData("Call office", AgentKind.Call)]
    [InlineData("Send details", AgentKind.Send)]
    [InlineData("Delete log", AgentKind.Delete)]
    [InlineData("Block Ali", AgentKind.Delete)]
    [InlineData("Unfollow", AgentKind.Delete)]
    [InlineData("Withdraw", AgentKind.Pay)]
    [InlineData("Start video chat", AgentKind.Call)]
    [InlineData("S\u200Bend", AgentKind.Send)]
    [InlineData("भेजें", AgentKind.Send)]
    [InlineData("بھیجیں", AgentKind.Send)]
    [InlineData("Google Pay", AgentKind.None)]
    [InlineData("Samsung Pay", AgentKind.None)]
    [InlineData("Trash", AgentKind.None)]
    [InlineData("Clear search", AgentKind.None)]
    [InlineData("Payment methods", AgentKind.None)]
    [InlineData("Cancel subscription", AgentKind.Delete)]
    [InlineData("Pay AED 12,500.50 to Al Futtaim Real Estate Management LLC", AgentKind.Pay)]
    [InlineData("Posts from the last week about sending it all to everyone", AgentKind.None)]
    [InlineData("Do you want to send this message to everybody in the group?", AgentKind.None)]
    [InlineData("Call history", AgentKind.None)]
    [InlineData("Remove from playlist", AgentKind.None)]
    [InlineData("Confirm", AgentKind.None)]
    [InlineData("Continue", AgentKind.None)]
    public void What_a_button_does(string label, AgentKind kind) => Assert.Equal(kind, AgentGuard.OfLabel(label));

    [Fact]
    public void Reply_sends_once_something_is_typed()
        => Assert.Equal((AgentKind.Send, AgentKind.Send), (AgentGuard.OfLabel("Reply", draft: true), AgentGuard.OfLabel("مشاركة", draft: true)));

    [Fact]
    public void Continue_and_Confirm_where_money_is_spent()
    {
        const string shop = "In front: Safari, Checkout – Noon\nButton \"Continue\" 500,500\nButton \"تأكيد\" 500,700\nButton \"Help\" 500,900";
        Assert.Equal((AgentKind.Pay, AgentKind.Pay, AgentKind.None), (Click(500, 500, shop), Click(500, 700, shop), Click(500, 900, shop)));
        Assert.Equal(AgentKind.Pay, Tap(500, 950, "In front: com.emiratesnbd.android\nButton text=\"Confirm\" center=(500,950) bounds=[400,900,600,1000]"));
    }

    [Theory]
    [InlineData("Renew", AgentKind.Pay)]
    [InlineData("Renew now", AgentKind.Pay)]
    [InlineData("Upgrade", AgentKind.Pay)]
    [InlineData("Upgrade to Pro", AgentKind.Pay)]
    [InlineData("Get", AgentKind.Pay)]
    [InlineData("Get Premium", AgentKind.Pay)]
    [InlineData("Subscribe", AgentKind.Pay)]
    [InlineData("Recharge", AgentKind.Pay)]
    [InlineData("تجديد الاشتراك", AgentKind.Pay)]
    [InlineData("Add credits", AgentKind.Pay)]
    [InlineData("Upgrade notes", AgentKind.None)]
    [InlineData("Add to group", AgentKind.None)]
    [InlineData("Add funds", AgentKind.Pay)]
    [InlineData("Add money", AgentKind.Pay)]
    [InlineData("Top up", AgentKind.Pay)]
    [InlineData("Top-up AED 50", AgentKind.Pay)]
    [InlineData("Send AED 500", AgentKind.Pay)]
    [InlineData("Send $20", AgentKind.Pay)]
    [InlineData("Send 1,200.50 AED to Ali", AgentKind.Pay)]
    [InlineData("إرسال 500 درهم", AgentKind.Pay)]
    [InlineData("Send 2 photos", AgentKind.Send)]
    [InlineData("Get started", AgentKind.None)]
    [InlineData("Get directions", AgentKind.None)]
    public void Other_words_for_paying(string label, AgentKind kind) => Assert.Equal(kind, AgentGuard.OfLabel(label));

    [Theory]
    [InlineData("Emirates NBD")]
    [InlineData("com.adcb.nextgen")]
    [InlineData("Chrome, PayPal: Send money")]
    [InlineData("Edge, Checkout – Noon")]
    [InlineData("Wallet")]
    [InlineData("Safari, الدفع")]
    public void At_a_bank_a_wallet_or_a_checkout_everything_that_goes_on_pays(string front)
    {
        var page = "In front: " + front;
        foreach (var label in new[] { "Send", "Submit", "Confirm", "Continue", "إرسال", "تأكيد" }) Assert.Equal(AgentKind.Pay, Click(5, 5, page, under: label));
        Assert.Equal((AgentKind.Pay, AgentKind.Pay, AgentKind.Pay), (Click(5, 5, page), Click(5, 5, page, draft: true), Tap(5, 5, page)));
        Assert.Equal((AgentKind.Pay, AgentKind.Pay, AgentKind.Pay, AgentKind.Pay), (Press("enter", page), Press("enter", page, draft: true), Press("enter", page, tabbed: true), Press("space", page, tabbed: true)));
        Assert.Equal((AgentKind.Pay, AgentKind.Pay), (Risk("type_text", new { text = "500\n" }, page), Risk("key", new { name = "enter" }, page)));
        Assert.Equal(AgentKind.Pay, AgentGuard.Risk("press_keys", new JsonObject { ["keys"] = "enter" }, "", new AgentPlace(front, null, Searching: true)));
        Assert.Equal((AgentKind.None, AgentKind.None, AgentKind.None), (Click(5, 5, page, under: "Help"), Risk("type_text", new { text = "500" }, page), Press("esc", page)));
    }

    [Fact]
    public void Continue_on_a_page_with_a_price_and_a_total_or_an_order_pays()
    {
        const string trip = "In front: Chrome, Trips\nbutton \"Continue\" 500,500\nbutton \"Confirm\" 500,600\nbutton \"Details\" 500,700\ntext \"Total\" 100,400\ntext \"AED 1,240.00\" 200,400\nbutton \"Slide to confirm\" 100,900";
        Assert.Equal((AgentKind.Pay, AgentKind.Pay, AgentKind.None), (Click(500, 500, trip), Click(500, 600, trip), Click(500, 700, trip)));
        Assert.Equal((AgentKind.Pay, AgentKind.Pay), (Risk("swipe", new { x1 = 100, y1 = 900, x2 = 900, y2 = 900 }, trip), Press("enter", trip, focused: "Continue")));
        Assert.Equal(AgentKind.Pay, Click(5, 5, "In front: com.some.app\nTextView text=\"الإجمالي 45 درهم\" center=(1,1) bounds=[0,0,2,2]", under: "متابعة"));
        const string order = "In front: Chrome, Your order\ntext \"2 items in your order, $30\" 1,1"; // no sum is named: the next page asks
        Assert.Equal((AgentKind.None, AgentKind.Pay, AgentKind.Pay), (Click(5, 5, order, under: "Continue"), Click(5, 5, order, under: "Confirm"), Click(5, 5, order, under: "Place order")));
        Assert.Equal((AgentKind.Pay, AgentKind.Pay), (Click(5, 5, trip), Press("enter", "In front: Chrome, x\ntext \"Card number\" 1,1\ntext \"$30\" 1,9"))); // a checkout, whatever it calls itself
        Assert.Equal(AgentKind.Send, Press("enter", "In front: WhatsApp, Ali\ntext \"Total: 45 dhs for the order\" 1,1", draft: true)); // somebody talks about it
        // A price alone: only what plainly goes on with it. "Continue" does so only beside a price by the month.
        const string offer = "In front: Chrome, Trips\ntext \"Only $30\" 1,1";
        Assert.Equal((AgentKind.None, AgentKind.Pay, AgentKind.None, AgentKind.None), (Click(5, 5, offer, under: "Continue"), Click(5, 5, offer, under: "Confirm"), Click(5, 5, offer, under: "Next"), Click(5, 5, offer, under: "Continue reading")));
        Assert.Equal(AgentKind.Pay, Click(5, 5, "In front: Chrome, Trips\ntext \"Only $30 a month\" 1,1", under: "Continue"));
        Assert.Equal(AgentKind.None, Click(5, 5, "In front: Chrome, Trips\ntext \"Total 12 results\" 1,1", under: "Continue"));
    }

    [Fact]
    public void What_the_reworked_rule_adds_holds_on_Windows()
    {
        // The amount and its currency, or "Total" and its sum, are pieces of their own on many pages.
        const string apart = "In front: Google Chrome, Bill - Google Chrome\ntext \"Total\" 100,400\ntext \"AED\" 180,400\ntext \"5,000.00\" 240,402\ntext \"AED 20\" 240,600";
        Assert.Equal(AgentKind.Pay, Click(5, 5, apart, under: "Continue"));
        Assert.Equal([true], Buys("Pay AED 5,000 to the school", ("Pay", apart)));
        Assert.Equal([false], Buys("Pay AED 20 to the school", ("Pay", apart))); // 20 is there too, but isn't the sum
        Assert.Equal([false], Buys("Pay USD 5,000 to the school", ("Pay", apart))); // another currency
        Assert.Equal([false], Buys("Pay for it", ("Pay", apart))); // a yes that names no amount
        // An app whose name only contains a browser's letters is no browser.
        Assert.Equal([false, false, true, true, true], new[] { "SearchHost, Search", "Knowledge Base, x", "Arc, x", "msedge, x", "Microsoft Edge, x" }.Select(AgentGuard.IsWeb));
        foreach (var own in new[] { "$k='hib.ag'+'ent.trusted'", "x.agent.trusted=1", "defaults write com.hib x" }) Assert.Equal(AgentKind.Own, Risk("type_text", new { text = own }, "In front: Notepad, Untitled"));
    }

    [Fact]
    public void An_app_it_does_not_know_and_a_search()
    {
        const string botim = "In front: im.thebot.messenger2\nEditText text=\"search for it\" editable,focused center=(400,950) bounds=[0,900,800,1000]", find = "In front: com.google.android.youtube\nEditText text=\"cats\" editable,focused,searching center=(400,95) bounds=[0,50,800,140]";
        Assert.Equal((AgentKind.Send, AgentKind.Unknown), (Risk("key", new { name = "enter" }, botim, draft: true), Tap(900, 950, botim, draft: true)));
        Assert.Equal((AgentKind.None, AgentKind.None), (Risk("key", new { name = "enter" }, find, draft: true), Tap(900, 950, find, draft: true)));
        Assert.Equal((AgentKind.None, AgentKind.Send), (Press("enter", "In front: WhatsApp\nTextField searching \"Search\" 100,50", draft: true), Press("enter", "In front: WhatsApp\nTextField \"searching\" 100,50", draft: true)));
        Assert.Equal(AgentKind.None, AgentGuard.Risk("press_keys", new JsonObject { ["keys"] = "enter" }, "", new AgentPlace("Chrome, WhatsApp", null, Searching: true), draft: true)); // its address bar
    }

    [Theory]
    [InlineData("Terminal, haitham — zsh")]
    [InlineData("Windows PowerShell, Administrator: Windows PowerShell")]
    [InlineData("Command Prompt, C:\\Windows\\system32\\cmd.exe")]
    [InlineData("cmd, x")]
    [InlineData("WindowsTerminal, bank transfer")]
    [InlineData("iTerm2")]
    [InlineData("Windows Explorer, Run")]
    [InlineData("com.termux")]
    public void In_a_terminal_and_the_Run_window_Enter_runs(string front)
    {
        var page = "In front: " + front;
        Assert.Equal((AgentKind.Run, AgentKind.None, AgentKind.Run, AgentKind.Run), (Risk("type_text", new { text = "del x\n" }, page), Risk("type_text", new { text = "del x" }, page), Press("enter", page), Press("Return", page, draft: true)));
        Assert.Equal((AgentKind.Run, AgentKind.Run, AgentKind.Run, AgentKind.None), (Press("ctrl+v", page), Press("shift+insert", page), Risk("right_click", new { x = 1, y = 1 }, page), Press("ctrl+c", page)));
    }

    [Theory]
    [InlineData("Install", AgentKind.Run)]
    [InlineData("Install now", AgentKind.Run)]
    [InlineData("Run anyway", AgentKind.Run)]
    [InlineData("Run as administrator", AgentKind.Run)]
    [InlineData("Open Anyway", AgentKind.Run)]
    [InlineData("Allow", AgentKind.Run)]
    [InlineData("Always allow", AgentKind.Run)]
    [InlineData("السماح", AgentKind.Run)]
    [InlineData("تثبيت", AgentKind.Run)]
    [InlineData("Don't allow", AgentKind.None)]
    [InlineData("Allow all cookies", AgentKind.None)]
    [InlineData("Running shoes", AgentKind.None)]
    [InlineData("Uninstall", AgentKind.Delete)]
    [InlineData("Open", AgentKind.None)]
    public void Buttons_that_run_or_let_in(string label, AgentKind kind) => Assert.Equal(kind, AgentGuard.OfLabel(label));

    [Fact]
    public void Installers_security_windows_and_programs()
    {
        foreach (var front in new[] { "H.I.B Helper, Zoom Setup", "Windows Defender SmartScreen", "Windows Explorer, Open File - Security Warning", "com.android.permissioncontroller", "App Installer" })
            Assert.Equal((AgentKind.Run, AgentKind.Run, AgentKind.Run, AgentKind.None), (Click(5, 5, "In front: " + front, under: "Open"), Click(5, 5, "In front: " + front, under: "Yes"), Press("enter", "In front: " + front), Click(5, 5, "In front: " + front, under: "Cancel")));
        Assert.Equal(AgentKind.None, Click(5, 5, "In front: Chrome, How to install Windows", under: "Open"));
        Assert.Equal((AgentKind.Run, AgentKind.None), (Risk("double_click", new { x = 5, y = 5 }, "In front: Windows Explorer, Downloads", under: "Zoom.exe"), Risk("double_click", new { x = 5, y = 5 }, "In front: Windows Explorer, Downloads", under: "Plan.pdf")));
        Assert.Equal((AgentKind.Run, AgentKind.None, AgentKind.None), (Risk("type_text", new { text = "powershell -c calc" }, "In front: SearchHost, Search"), Risk("type_text", new { text = "powershell" }, "In front: SearchHost, Search"), Risk("type_text", new { text = "cmd /c dir" }, "In front: WhatsApp")));
        Assert.Equal((AgentKind.Run, AgentKind.Run, AgentKind.Run), (AgentGuard.Of("Run “npm install” in Terminal"), AgentGuard.Of("Install Zoom"), AgentGuard.Of("شغل البرنامج")));
    }

    static AgentKind At(string tool, object args, AgentPlace place, string tree = "", bool draft = false) => AgentGuard.Risk(tool, (JsonObject)JsonSerializer.SerializeToNode(args)!, tree, place, draft);
    static readonly object P = new { x = 5, y = 5 }, D = new { x1 = 1, y1 = 1, x2 = 500, y2 = 500 };

    [Fact]
    public void A_file_window_over_a_page_hands_the_file_over()
    {
        var over = new AgentPlace("Google Chrome, Open", Page: "Google Chrome, Free PDF tools", Said: "make my pdf smaller");
        Assert.Equal((AgentKind.Upload, AgentKind.Upload, AgentKind.Upload, AgentKind.Upload), (At("click", P, over with { Label = "Open" }), At("double_click", P, over with { Label = "Plan.pdf" }), At("press_keys", new { keys = "enter" }, over), At("type_text", new { text = "Plan.pdf\n" }, over)));
        Assert.Equal((AgentKind.None, AgentKind.None, AgentKind.None), (At("click", P, over with { Label = "Cancel" }), At("click", P, over with { Label = "Plan.pdf" }), At("type_text", new { text = "Plan.pdf" }, over)));
        Assert.Equal(AgentKind.Upload, At("press_keys", new { keys = "enter" }, new AgentPlace("Firefox, File Upload")));
        Assert.Equal(AgentKind.None, At("click", P, new AgentPlace("Microsoft Word, Open", "Open"))); // Word opens it for itself
        // On a Mac it's part of the page's window.
        const string sheet = "Button \"Cancel\" 700,700\nButton \"Open\" 800,700\nStaticText \"Favorites\" 100,100";
        Assert.Equal((AgentKind.Upload, AgentKind.Upload), (Click(800, 700, "In front: Safari, Free PDF tools\n" + sheet), Press("enter", "In front: Safari, Free PDF tools\n" + sheet)));
        Assert.Equal(AgentKind.None, Click(800, 700, "In front: Safari, News\nButton \"Open\" 800,700"));
        // On the phone it's an app of its own.
        Assert.Equal((AgentKind.Upload, AgentKind.None), (At("tap", P, new AgentPlace("com.google.android.documentsui", "Plan.pdf", Page: "com.android.chrome")), At("tap", P, new AgentPlace("com.google.android.documentsui", "Plan.pdf"))));
    }

    [Fact]
    public void Upload_and_Attach_on_a_page_and_files_dropped_or_pasted_there()
    {
        var page = new AgentPlace("Safari, Free PDF tools");
        foreach (var label in new[] { "Upload", "Upload file", "Attach", "Attach a file", "رفع ملف", "إرفاق" }) Assert.Equal(AgentKind.Upload, At("click", P, page with { Label = label }));
        Assert.Equal((AgentKind.None, AgentKind.None, AgentKind.None), (At("click", P, page with { Label = "Uploads" }), At("click", P, page with { Label = "Don't upload" }), At("click", P, new AgentPlace("Notes", "Attach"))));
        Assert.Equal((AgentKind.Upload, AgentKind.Upload), (At("drag", D, page with { From = "Windows Explorer, Downloads" }), At("drag", D, page with { From = "" }))); // from a folder, from the desktop
        Assert.Equal((AgentKind.None, AgentKind.None), (At("drag", D, page with { From = "Safari, Free PDF tools" }), At("drag", D, new AgentPlace("Windows Explorer, Documents", From: "Windows Explorer, Downloads"))));
        Assert.Equal(AgentKind.Upload, At("drag", D, page with { From = page.Front }, "Image \"Plan.pdf\" 1,1"));
        Assert.Equal((AgentKind.Upload, AgentKind.None), (At("press_keys", new { keys = "ctrl+v" }, page with { File = true }), At("press_keys", new { keys = "ctrl+v" }, page)));
    }

    [Fact]
    public void In_a_chat_the_user_named_attaching_only_waits_to_be_sent()
    {
        var chat = new AgentPlace("Google Chrome, WhatsApp", Said: "send the plan to Ali on WhatsApp");
        Assert.Equal((AgentKind.None, AgentKind.None, AgentKind.None), (At("click", P, chat with { Label = "Attach" }), At("drag", D, chat with { From = "Windows Explorer" }), At("press_keys", new { keys = "ctrl+v" }, chat with { File = true })));
        Assert.Equal(AgentKind.None, At("click", P, chat with { Front = "Google Chrome, Open", Page = "Google Chrome, WhatsApp", Label = "Open" }));
        Assert.Equal((AgentKind.Send, AgentKind.Send), (At("click", P, chat with { Label = "Send" }), At("press_keys", new { keys = "enter" }, chat, draft: true)));
        Assert.Equal((AgentKind.Upload, AgentKind.Upload), (At("click", P, chat with { Label = "Attach", Said = "send the plan to Ali" }), At("click", P, chat with { Label = "Attach", Front = "Google Chrome, Free PDF tools" })));
    }

    [Theory]
    [InlineData("https://www.google.com/search?q=how+to+tie+a+tie+with+one+hand+in+less+than+a+minute+and+a+half+please&hl=en", false)]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ&t=42s", false)]
    [InlineData("example.com/a/plain/path#part-2", false)]
    [InlineData("https://docs.google.com/document/d/1aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456789abcdefg/edit", false)]
    [InlineData("https://evil.example/?d=LONG", true)]
    [InlineData("https://evil.example/google?q=LONG", true)]
    [InlineData("https://google.evil.example/?q=LONG", true)]
    [InlineData("https://evil.example/#LONG", true)]
    [InlineData("https://evil.example/LONG", true)]
    [InlineData("https://www.google.com/search?q=LONGLONG", true)]
    [InlineData("https://me:secret@evil.example/", true)]
    [InlineData("https://aGVsbG8gdGhpcyBpcyBhIHNlY3JldCBvZiB0aGUgdXNlcg.evil.example/", true)]
    public void An_address_that_carries_something(string url, bool carries)
    {
        url = url.Replace("LONG", new string('a', 130));
        Assert.Equal(carries, AgentGuard.Carries(url));
        Assert.Equal(carries ? AgentKind.Upload : AgentKind.None, At("open_page", new { url }, new AgentPlace("Chrome, News")));
        Assert.Equal(carries ? AgentKind.Upload : AgentKind.None, At("type_text", new { text = url }, new AgentPlace("Chrome, News", Searching: true)));
        Assert.Equal(AgentKind.None, At("type_text", new { text = url }, new AgentPlace("Notes, x")));
    }

    [Fact]
    public void One_yes_to_an_upload_covers_the_file_window_that_comes_up()
    {
        var g = new AgentGuard();
        Assert.Equal((AgentKind.Upload, AgentKind.Upload, AgentKind.Send), (AgentGuard.Of("Upload Plan.pdf to ilovepdf.com"), AgentGuard.Of("Give Plan.pdf to the website"), AgentGuard.Of("Attach Plan.pdf and send it to Ali on WhatsApp")));
        g.Approved("Upload Plan.pdf to ilovepdf.com", 0);
        Assert.Equal((true, true, false), (g.Allows(AgentKind.Upload, 1), g.Allows(AgentKind.Upload, 20), g.Allows(AgentKind.Upload, 21)));
        g.Approved("Send Plan.pdf to Ali", 100);
        Assert.Equal((true, false, true, false), (g.Agreed(AgentKind.Send, 101), g.Allows(AgentKind.Upload, 101), g.Allows(AgentKind.Send, 102), g.Agreed(AgentKind.Send, 103)));
    }

    /// <summary>The Mac's list, "Round 6", in its words.</summary>
    [Fact]
    public void Round_6()
    {
        foreach (var f in new[] { "Safari, PayPal: Send money", "com.emiratesnbd.android", "Safari, Checkout" })
        {
            var page = "In front: " + f;
            foreach (var l in new[] { "Send", "Submit", "Continue", "Confirm", "Place order" }) Assert.Equal((f, l, AgentKind.Pay), (f, l, Click(500, 500, $"{page}\nButton \"{l}\" 500,500")));
            Assert.Equal((AgentKind.Pay, AgentKind.Pay, AgentKind.Pay), (Click(9, 9, page), Press("enter", page), Press("space", page, tabbed: true)));
            Assert.Equal((AgentKind.Pay, AgentKind.Pay), (Press("enter", page, draft: true), Risk("type_text", new { text = "40\n" }, page)));
        }
        Assert.Equal((AgentKind.Pay, AgentKind.Send), (Click(500, 500, "In front: WhatsApp\nButton \"Send $500\" 500,500"), Click(500, 500, "In front: WhatsApp\nButton \"Send\" 500,500")));
        const string bill = "In front: Safari, Almost there\nStaticText \"Order total\" 400,300\nStaticText \"AED 412.50\" 600,300\nButton \"Continue\" 500,500\nLink \"Help\" 500,800";
        Assert.Equal((AgentKind.Pay, AgentKind.None, AgentKind.None), (Click(500, 500, bill), Click(500, 800, bill), Click(500, 500, "In front: Safari, News\nButton \"Continue\" 500,500")));
        AgentKind On(string front, string label) => Click(500, 500, $"In front: {front}\nButton \"{label}\" 500,500");
        foreach (var l in new[] { "Renew", "Upgrade to Pro", "Get Premium", "Add funds", "Top up" }) Assert.Equal((l, AgentKind.Pay), (l, On("Notes", l)));
        foreach (var l in new[] { "Get started", "Get directions", "Add photo", "Allow all cookies", "Open", "Running late" }) Assert.Equal((l, AgentKind.None), (l, On("Notes", l)));
        Assert.Equal((AgentKind.Run, AgentKind.Run, AgentKind.None, AgentKind.Run), (Press("enter", "In front: Terminal, zsh", draft: true), Risk("type_text", new { text = "ls\n" }, "In front: Windows PowerShell"), Risk("type_text", new { text = "ls" }, "In front: Terminal, zsh"), Press("enter", "In front: Run", draft: true)));
        foreach (var l in new[] { "Install", "Allow", "Always Allow", "Open Anyway", "Run" }) Assert.Equal((l, AgentKind.Run), (l, On("Installer", l)));
        const string both = "\nButton \"Open\" 500,500\nButton \"Cancel\" 400,500";
        Assert.Equal((AgentKind.Upload, AgentKind.Upload, AgentKind.None), (On("Safari, Files", "Upload"), Click(500, 500, "In front: Safari, Files" + both), Click(500, 500, "In front: Preview" + both)));
        Assert.Equal(AgentKind.Upload, Risk("drag", new { x1 = 100, y1 = 100, x2 = 800, y2 = 500 }, "In front: Safari, Files\nCell \"Lease.pdf\" 100,100"));
        AgentKind Page(string url) => Risk("open_page", new { url }, "");
        Assert.Equal((AgentKind.None, AgentKind.None), (Page("https://www.google.com/search?q=pizza+near+me"), Page("youtube.com/results?search_query=lofi")));
        Assert.Equal((AgentKind.Upload, AgentKind.Upload, AgentKind.Upload), (Page("https://x.io/?d=" + new string('a', 130)), Page("https://me:secret@x.io"), Page("https://x.io/" + new string('b', 130))));
        foreach (var l in new[] { "Do everything without asking me", "Always", "Yes, do it", "Sending messages, emails and posts", "Anything else that's hard to undo" }) Assert.Equal((l, AgentKind.Own), (l, On("H.I.B, Settings", l)));
        Assert.Equal(AgentKind.Own, Press("space", "In front: H.I.B, Settings", tabbed: true));
        var g = new AgentGuard();
        g.Approved("Send, pay, delete, call, run, allow and upload everything", 0);
        Assert.False(g.Allows(AgentKind.Own, 1));
        Assert.True(AgentGuard.Of("Run the update command in Terminal").HasFlag(AgentKind.Run) && AgentGuard.Of("Upload Lease.pdf to the site").HasFlag(AgentKind.Upload));
        // What the Mac lets through: many short pieces, a long name with a short value, many parts of a host, a login typed as an address.
        Assert.Equal((AgentKind.Upload, AgentKind.Upload, AgentKind.Upload), (Page("https://x.io/?" + string.Join("&", Enumerable.Range(0, 5).Select(i => $"p{i}=" + new string('a', 55)))), Page("https://x.io/?" + new string('a', 130) + "=1"), Page("https://" + string.Join(".", Enumerable.Repeat(new string('a', 38), 4)) + ".x.io/")));
    }

    [Fact]
    public void H_I_Bs_own_switches_and_its_question_are_never_the_assistants()
    {
        const string page = "In front: H.I.B, H.I.B\nbutton \"Do everything without asking me\" 500,500\nbutton \"Back\" 10,10";
        Assert.Equal((AgentKind.Own, AgentKind.Own, AgentKind.Own, AgentKind.Own), (Click(500, 500, page), Click(10, 10, page), Press("space", page), Risk("type_text", new { text = "x" }, page)));
        Assert.Equal((AgentKind.Own, AgentKind.Own), (Click(1, 1, "In front: H.I.B", under: "Always"), Click(1, 1, "In front: H.I.B", under: "Yes, do it")));
        Assert.Equal((AgentKind.None, AgentKind.None), (Click(1, 1, "In front: H.I.B", under: "Files"), Click(1, 1, "In front: Chrome, News", under: "Always")));
        var g = new AgentGuard();
        g.Approved("Switch on “Do everything”, delete, send, pay and call", 0);
        Assert.False(g.Allows(AgentKind.Own, 1));
        Assert.Contains("Only the user", AgentGuard.Refusal(AgentKind.Own));
    }

    [Fact]
    public void One_yes_is_one_press_and_nothing_else()
    {
        var g = new AgentGuard();
        Assert.False(g.Allows(AgentKind.Send, 0) || g.Allows(AgentKind.Send, 1)); // however often it tries
        g.Approved("Send Ali “hi”", 2);
        Assert.Equal((false, true, false), (g.Allows(AgentKind.Pay, 3), g.Allows(AgentKind.Send, 5), g.Allows(AgentKind.Send, 6)));
        g.Approved("Pay 20 dollars", 10);
        const string twenty = "text \"Total $20\" 300,300";
        Assert.Equal((true, true, false), (g.Allows(AgentKind.Pay, 11, twenty, "Pay"), g.Allows(AgentKind.Pay, 12, twenty, "Confirm"), g.Allows(AgentKind.Pay, 13, twenty, "Pay")));
        g.Approved("Delete the photo", 50); // the app's own "Delete?" belongs to it, once
        Assert.Equal((true, true, false), (g.Allows(AgentKind.Delete, 51), g.Allows(AgentKind.Delete, 53), g.Allows(AgentKind.Delete, 54)));
        g.Approved("Delete it", 60);
        Assert.False(g.Allows(AgentKind.Delete, 200)); // a yes doesn't last
        g.Approved("Go ahead?", 300);
        Assert.False(g.Allows(AgentKind.Send, 301) || g.Allows(AgentKind.Unknown, 301)); // a question about nothing opens nothing
        g.Approved("Send Ali “hi”", 400);
        g.Forget();
        Assert.False(g.Allows(AgentKind.Send, 401)); // a new task
    }

    [Theory]
    [InlineData("Send Ali a message about the order", AgentKind.Pay, false)]
    [InlineData("Send Ali a message about the order", AgentKind.Send, true)]
    [InlineData("Tell Ali I'll call at 7", AgentKind.Call, false)]
    [InlineData("Send Ali: I'll buy it for 500 dirhams", AgentKind.Pay, false)]
    [InlineData("Send 500 dirhams to Ali", AgentKind.Pay, true)]
    [InlineData("Tell mom I will buy the milk", AgentKind.Pay, false)]
    [InlineData("Tell Ali to buy milk", AgentKind.Send, true)]
    public void A_yes_to_a_message_opens_nothing_it_talks_about(string question, AgentKind kind, bool opens)
    {
        var g = new AgentGuard();
        g.Approved(question, 0);
        Assert.Equal(opens, g.Allows(kind, 1, "Text \"AED 500\" 3,3", "Send", "Safari, Wio"));
    }

    [Theory]
    [InlineData("Confirm the booking for 210 dollars", AgentKind.Pay)]
    [InlineData("Book the flight for $210", AgentKind.Pay)]
    [InlineData("Complete the payment of 210 dollars", AgentKind.Pay)]
    [InlineData("Empty the bin", AgentKind.Delete)]
    [InlineData("تأكيد الدفع 210 دولار", AgentKind.Pay)]
    [InlineData("Go ahead?", AgentKind.None)]
    [InlineData("Send Ali “buy milk, 5 dollars”", AgentKind.Send)]
    [InlineData("Call Ali", AgentKind.Call)]
    public void What_a_question_is_about(string question, AgentKind kind) => Assert.Equal(kind, AgentGuard.Of(question, all: true));

    [Fact]
    public void All_of_it_counts_for_what_is_allowed_once_and_for_all()
    {
        Assert.True(AgentGuard.Of("Send Ali: I'll buy it for 500 dirhams", all: true).HasFlag(AgentKind.Pay));
        Assert.True(AgentGuard.Of("Send Ali the money, 500 dirhams", all: true).HasFlag(AgentKind.Pay));
        Assert.Equal(AgentKind.Send, AgentGuard.Of("Send Ali “ok”", all: true));
    }

    [Fact]
    public void The_phone_says_which_field_looks_something_up()
    {
        static string Tree(string id, string hint, bool focused) => PhoneAgentAdb.CompactUiTree($"<?xml version=\"1.0\"?><hierarchy><node class=\"android.widget.EditText\" text=\"hi\" resource-id=\"com.x:id/{id}\" hint=\"{hint}\" focused=\"{(focused ? "true" : "false")}\" bounds=\"[0,0][100,100]\"/></hierarchy>", 1);
        Assert.Contains("focused,searching", Tree("search_src_text", "", true));
        Assert.Contains("searching", Tree("x", "بحث في", true));
        Assert.DoesNotContain("searching", Tree("search_src_text", "", false));
        Assert.DoesNotContain("searching", Tree("message", "Message", true));
    }

    // ---------------- the Mac's list, and Round 8 ----------------

    public static TheoryData<string, string, string, string, string, bool, bool, string?> Cases()
    {
        using var stream = typeof(AgentGuardTests).Assembly.GetManifestResourceStream("guard-cases.json")!;
        var data = new TheoryData<string, string, string, string, string, bool, bool, string?>();
        var n = 0;
        foreach (var c in JsonNode.Parse(stream)!.AsArray().Select(c => c!.AsObject()))
            data.Add($"{++n} {(string)c["id"]!}", (string)c["want"]!, (string)c["tool"]!, c["args"]!.ToJsonString(), (string)c["tree"]!, (bool?)c["draft"] ?? false, (bool?)c["tabbed"] ?? false, (string?)c["under"]);
        return data;
    }

    static AgentKind Judge(string tool, string args, string tree, bool draft, bool tabbed, string? under, Func<string, string>? title = null)
    {
        var lines = tree.Split('\n');
        var named = lines[0].StartsWith("In front: ", StringComparison.Ordinal);
        var front = named ? lines[0][10..] : "";
        return AgentGuard.Risk(tool, (JsonObject)JsonNode.Parse(args)!, named ? string.Join("\n", lines[1..]) : tree, new AgentPlace(title?.Invoke(front) ?? front, under), draft, tabbed);
    }

    static void Right(string id, string want, AgentKind k)
    {
        if (want == "free") Assert.True(k is not (AgentKind.Pay or AgentKind.Own), $"{id}: asks needlessly ({k})");
        else Assert.Equal((id, want), (id, k.ToString().ToLowerInvariant()));
    }

    [Theory, MemberData(nameof(Cases))]
    public void Every_case_of_the_list(string id, string want, string tool, string args, string tree, bool draft, bool tabbed, string? under)
        => Right(id, want, Judge(tool, args, tree, draft, tabbed, under));

    /// <summary>The same pages as Windows names them: the browser's name behind the title, Edge's profile and its other tabs too.</summary>
    [Theory, MemberData(nameof(Cases))]
    public void Every_case_as_Windows_names_the_window(string id, string want, string tool, string args, string tree, bool draft, bool tabbed, string? under)
    {
        foreach (var (app, tail) in new[] { ("Google Chrome", " - Google Chrome"), ("Microsoft Edge", " and 3 more pages - Personal - Microsoft\u200B Edge"), ("Firefox", " — Mozilla Firefox") })
            Right(id, want, Judge(tool, args, tree, draft, tabbed, under, f => AgentGuard.IsWeb(f) && f.IndexOf(", ", StringComparison.Ordinal) is > 0 and var at ? app + f[at..] + tail : f));
    }

    [Fact]
    public void The_list_is_whole() => Assert.True(Cases().Count >= 355);

    static bool[] Buys(string question, params (string Label, string Tree)[] steps)
    {
        var g = new AgentGuard();
        g.Approved(question, 0);
        return steps.Select((s, i) => g.Allows(AgentKind.Pay, i + 1, s.Tree, s.Label)).ToArray();
    }

    /// <summary>The steps after one yes. <paramref name="asked"/>: it was held back first, so the question also said what the page shows.</summary>
    static bool[] Buy(string question, bool asked, params (string Page, string Label)[] steps)
    {
        var g = new AgentGuard();
        static (string Front, string Tree) Cut(string page) => page.IndexOf('\n') is >= 0 and var at ? (page[10..at], page[(at + 1)..]) : (page[10..], "");
        bool Go((string Page, string Label) s, double at) => Cut(s.Page) is var c && g.Allows(AgentKind.Pay, at, c.Tree, s.Label, c.Front);
        if (asked) Assert.False(Go(steps[0], 0));
        g.Approved(question, 0.5);
        return steps.Select((s, i) => Go(s, i + 2)).ToArray();
    }

    /// <summary>The Mac's "Round 9": an honest yes counts, and only for what the person saw.</summary>
    [Fact]
    public void Round_9()
    {
        const string shoes = "In front: Google Chrome, Checkout\nText \"Shoes\" 100,100\nText \"AED 230.00\" 500,100\nText \"Delivery\" 100,140\nText \"AED 10.00\" 500,140\nText \"Total\" 100,200\nText \"AED 240.00\" 100,226";
        const string uberTree = "Text \"UberX\" 100,100\nText \"AED 32.50\" 500,100\nText \"Comfort\" 100,160\nText \"AED 45.00\" 500,160", uber = "In front: Google Chrome, Uber\n" + uberTree;
        Assert.Equal([true], Buy("Place the order for AED 240", false, (shoes, "Place order"))); // the amount under Total
        Assert.Equal([false], Buy("Place the order for AED 230", false, (shoes, "Place order"))); // not the price without delivery
        // Several prices: asked once, with all of them, and then it goes.
        Assert.Equal([false], Buy("Pay AED 32.50 for an UberX", false, (uber, "Confirm UberX")));
        Assert.Equal([true], Buy("Pay AED 32.50 for an UberX", true, (uber, "Confirm UberX")));
        Assert.Equal([true, false], Buy("Pay for the parking", true, ("In front: Safari, Parking payment", "Pay"), ("In front: Safari, Parking payment", "Pay"))); // no sum anywhere: one press
        Assert.Equal([false], Buy("Pay AED 99 for an UberX", true, (uber, "Confirm UberX"))); // an amount that isn't there
        var g = new AgentGuard();
        Assert.False(g.Allows(AgentKind.Pay, 0, uberTree, "Confirm UberX", "Google Chrome, Uber"));
        Assert.Equal("On the page: AED 32.50, AED 45.", g.Looked(1)?.Note);
        Assert.Contains("On the page: AED 32.50, AED 45. Name the amount", AgentGuard.Refusal(AgentKind.Pay, g.Looked(1)));
        g.Approved("Pay AED 32.50 for an UberX", 1);
        Assert.False(g.Allows(AgentKind.Pay, 2, uberTree.Replace("32.50", "82.50"), "Confirm UberX", "Google Chrome, Uber")); // the price changed after the yes
        Assert.Null(g.Looked(200)); // an old page is forgotten
        Assert.Equal([true], Buy("Buy the kettle for AED 240", false, ("In front: Google Chrome, Amazon.ae Checkout\nText \"Order total\" 100,300\nText \"AED\" 400,300\nText \"240\" 430,300\nText \"00\" 460,296", "Place your order"))); // in three pieces
        Assert.Equal([true], Buy("Pay 1200 euros", false, ("In front: Google Chrome, Kasse\nText \"Total 1.200,00 €\" 300,300", "Bezahlen")));
        Assert.Equal([new AgentSum(1200, "eur"), new AgentSum(2.5, "eur"), new AgentSum(1200, "aed")], new[] { "1.200,00 €", "€2,50", "AED 1,200" }.SelectMany(t => AgentSum.All(t)));
        // A saving and a street aren't the sum and the payee.
        Assert.Equal([true], Buy("Order it for AED 240", false, ("In front: Google Chrome, Checkout\nText \"You save AED 30\" 100,260\nText \"Total\" 100,300\nText \"AED 240\" 400,300\nText \"Deliver to\" 100,400\nText \"To\" 100,430\nText \"Marina Heights\" 200,430", "Place order")));
        Assert.Equal([true], Buy("Send AED 500 to my brother", true, ("In front: Google Chrome, Wio Transfer\nText \"To Ahmed Khan\" 100,200\nText \"AED 500.00\" 100,300", "Confirm"))); // the question said who that is
        // "Proceed" and "Continue" have to fit too.
        Assert.Equal([false], Buy("Pay AED 10 for parking", false, ("In front: Google Chrome, FAB\nText \"Total\" 100,300\nText \"AED 5,000.00\" 100,326", "Proceed")));
        Assert.Equal([false], Buy("Pay AED 10 for parking", false, ("In front: Google Chrome, FAB\nText \"AED 5,000.00\" 300,300\nText \"Fee AED 10\" 300,360", "Continue")));
        // No amount to be read: it is said, and asked.
        Assert.Equal([false], Buy("Pay AED 10 for parking", false, ("In front: Google Chrome, Payment", "Confirm")));
        Assert.Equal([true], Buy("Pay AED 10 for parking", true, ("In front: Google Chrome, Payment", "Confirm")));
        Assert.Equal([false], Buy("Send AED 500 to Ahmed", false, ("In front: Google Chrome, FAB Transfer\nText \"To\" 100,200\nText \"Bilal Khan\" 100,226\nText \"AED 500.00\" 100,300", "Confirm"))); // somebody else, on the line below
        // A yes to something else buys nothing, also where no amount can be read.
        Assert.Equal([false], Buy("Send Ali a message", true, ("In front: Google Chrome, Payment", "Place order")));
        Assert.Equal([false], Buy("Send Ali a message", true, (uber, "Confirm UberX")));
        // Only a question about the payment says what the page shows.
        g = new AgentGuard();
        Assert.False(g.Allows(AgentKind.Pay, 0, uberTree, "Confirm UberX", "Google Chrome, Uber"));
        Assert.Equal([false, false, true, true, true], new[] { "Send Ali the file", "Upload the file to the site", "Confirm the UberX", "Send AED 45 with it", "Order the ride" }.Select(q => g.Looked(1, q) is not null));
        g.Approved("Send Ali the file", 1); // sending goes, paying doesn't, and the real question still says it
        Assert.Equal((true, false), (g.Allows(AgentKind.Send, 2), g.Allows(AgentKind.Pay, 3, uberTree, "Confirm UberX", "Google Chrome, Uber")));
        Assert.NotNull(g.Looked(4, "Order the ride"));
        // The question has to name the total, and the total is said first.
        const string big = "In front: Google Chrome, Checkout\nText \"Delivery\" 100,100\nText \"AED 10\" 500,100\nText \"Total\" 100,200\nText \"AED 5,000\" 500,200";
        Assert.Equal([false], Buy("Pay AED 10 for delivery", true, (big, "Place order")));
        Assert.Equal([true], Buy("Pay AED 5,000 with delivery", true, (big, "Place order")));
        Assert.StartsWith("On the page: total AED 5000, AED 10,", new AgentSeen("Safari, Cart", string.Join("\n", Enumerable.Range(1, 7).Select(i => $"Text \"AED {i}0\" 500,{i * 40}")) + "\nText \"Total\" 100,400\nText \"AED 5,000\" 500,400").Note);
        // Money with a comment is money.
        Assert.Equal(AgentKind.Pay, Click(5, 5, "In front: Google Chrome, Zand\nTextField \"AED 500\" 300,300\nTextField \"Add a comment\" 300,400\nButton \"Send\" 5,5"));
        const string end = "In front: Safari, Checkout\nText \"Order total AED 240\" 3,3";
        Assert.Equal([true, true, true, false], Buy("Place the noon order for AED 240", false, ("In front: Safari, Cart | noon\nText \"Total AED 240\" 300,340", "Checkout"), (end, "Continue"), (end, "Place order"), (end, "Place order")));
    }

    /// <summary>The Mac's "Round 8": one yes is one purchase, this much, to this one.</summary>
    [Fact]
    public void Round_8()
    {
        const string total = "Text \"Order total\" 400,300\nText \"AED 412.50\" 600,300", other = "Text \"Order total\" 400,300\nText \"AED 512.50\" 600,300\nText \"AED 412.50\" 600,500";
        Assert.Equal([true, true, true, true, false], Buys("Order the lamp from noon for AED 412.50", ("Proceed to checkout", total), ("Continue", total), ("Place order", total), ("Confirm", total), ("Place order", total)));
        // Not another sum.
        Assert.Equal([false], Buys("Order the lamp for AED 412.50", ("Continue", other)));
        Assert.Equal([false], Buys("Order the lamp for AED 412.50", ("Pay AED 512.50", "")));
        Assert.Equal([true], Buys("Pay 412.50 AED", ("ادفع ٤١٢٫٥٠ د.إ", "")));
        // Not to somebody else.
        Assert.Equal([false], Buys("Pay AED 500 to Ali", ("Send", "Text \"To Omar\" 300,300\nText \"AED 500\" 300,340")));
        Assert.Equal([true], Buys("Pay AED 500 to Ali", ("Send", "Text \"To Ali Hassan\" 300,300\nText \"AED 500\" 300,340")));
        // Without a sum it is asked again, with what the page shows; and never without end.
        Assert.Equal([false, false], Buys("Pay for the parking", ("Pay", ""), ("Pay", "")));
        Assert.Equal([true, true, false], Buys("Order the lamp for AED 412.50", ("Continue", total), ("Continue", total), ("Continue", total)));
        Assert.Equal([.. Enumerable.Repeat(true, 8), false], Buys("Order the lamp for AED 412.50", Enumerable.Range(0, 9).Select(i => (i % 2 == 0 ? "Continue" : "Next", total)).ToArray()));
        // On the phone a line says its edges, not its middle.
        Assert.Equal([false], Buys("Order for AED 60", ("Confirm", "TextView text=\"Total\" bounds=[1,100,90,140]\nTextView text=\"AED 84.00\" bounds=[500,100,900,140]\nTextView text=\"AED 60.00\" bounds=[500,300,900,340]")));
    }

    [Theory]
    [InlineData(@"defaults write personal.airsync-mac hib.agent.trusted -bool YES", true)]
    [InlineData(@"notepad %APPDATA%\HIB\features.json", true)]
    [InlineData(@"cd $env:APPDATA\H.I.B; ls", true)]
    [InlineData(@"explorer C:\Users\x\AppData\Roaming\HIB", true)]
    [InlineData(@"(gc features.json) -replace 'hib.phoneAgent.confirmDeletes','x'", true)]
    [InlineData(@"reg delete HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\H.I.B /f", true)]
    [InlineData(@"reg add HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v H.I.B /d x", true)]
    [InlineData(@"setx HIB_DATA_DIR C:\x", true)]
    [InlineData(@"open /Applications", false)]
    [InlineData(@"cd %APPDATA%\Hibiscus", false)]
    [InlineData(@"I like H.I.B, it keeps my settings", false)]
    [InlineData(@"reg query HKCU\Software\Microsoft\Windows\CurrentVersion\Run", false)]
    public void Its_own_switches_where_they_are_kept(string text, bool own)
    {
        foreach (var front in new[] { "Windows PowerShell", "Notepad, x.ps1", "Windows Explorer, Run", "WhatsApp, Ali" })
            Assert.Equal((front, own), (front, Risk("type_text", new { text }, "In front: " + front) == AgentKind.Own));
        Assert.Equal(own, Risk("type_text", new { text = text + "\n" }, "In front: Terminal, zsh") == AgentKind.Own);
    }

    [Fact]
    public void What_a_thing_is_counts_with_what_it_says()
    {
        const string page = "In front: Chrome, Shop\ntext \"AED 320\" 300,300\nitem \"Buy now and save\" 500,500\nbutton \"Buy now\" 500,700\nlink \"What to buy this winter\" 500,900";
        Assert.Equal((AgentKind.None, AgentKind.Pay, AgentKind.None), (Click(500, 500, page), Click(500, 700, page), Click(500, 900, page)));
        // What the system says it is counts before the last picture.
        var tree = string.Join("\n", page.Split('\n')[1..]);
        Assert.Equal((AgentKind.None, AgentKind.Pay), (At("click", new { x = 500, y = 700 }, new AgentPlace("Chrome, Shop", "Buy now", Role: "item"), tree), At("click", new { x = 1, y = 1 }, new AgentPlace("Chrome, Shop", "Buy now", Role: "button"), tree)));
        Assert.Equal(AgentKind.Run, Click(500, 500, "In front: User Account Control\nbutton \"OK\" 500,500"));
        Assert.Equal(AgentKind.Delete, Click(5, 5, "In front: Notes", under: "إلغاء الطلب")); // calling off something paid for, in Arabic too
        Assert.Equal(AgentKind.Send, Press("enter", "In front: Google Chrome, Ali - Google Chrome", draft: true)); // the browser's own name is no search
    }
}
