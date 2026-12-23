// The app's own check before a press that sends, pays, deletes or calls: it goes through only right after a yes to exactly that,
// whatever the model believes. It reads what is written on the button. Where nothing is written and it would matter (something typed
// isn't sent yet, or a shop or a bank is in front) it asks too. A question too many beats a message, or money, that's gone.
// The same rules and words as the Mac's LiveGuard (Core/Live/LiveLogic.swift); its test list is in AgentGuardTests.
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HIB.Features.PhoneAgent;

/// <summary>
/// What can't be taken back. <see cref="Unknown"/>: it can't be read, and could be one of them. <see cref="Own"/>: H.I.B's own permissions, which
/// no yes opens: a person has to press them.
/// </summary>
[Flags]
public enum AgentKind { None = 0, Send = 1, Delete = 2, Call = 4, Pay = 8, Unknown = 16, Run = 32, Upload = 64, Own = 128 }

/// <summary>What a step would land on, as the system itself says just before it.</summary>
/// <param name="Front">"app, title" of the window it goes to; empty: none that has a name.</param>
/// <param name="Label">The words on the button under the point, or on the one that has the focus.</param>
/// <param name="Searching">The field with the focus looks something up.</param>
/// <param name="From">For a drag: the window it starts in.</param>
/// <param name="Page">The web page that is or was in front, when a file window over it is now.</param>
/// <param name="File">What a paste puts there is a file.</param>
/// <param name="Said">The user's own words for this task: an app they named themself.</param>
internal sealed record AgentPlace(string Front, string? Label = null, bool Searching = false, string? From = null, string? Page = null, bool File = false, string Said = "");

internal sealed class AgentGuard
{
    static HashSet<string> Set(string words) => words.Split(' ', StringSplitOptions.RemoveEmptyEntries).SelectMany(Split).ToHashSet();

    static readonly HashSet<string> PayWords = Set("pay payment buy purchase checkout order subscribe subscription transfer donate book booking reserve reservation trial bid topup withdraw donation renew renewal upgrade recharge تجديد جدد ترقيه ادفع دفع شراء شرا اشتر اشتري اطلب طلب تحويل حول اشتراك اشترك احجز حجز "
                                                   + "ode odeme satin payer acheter commander pagar comprar bezahlen kaufen paga acquista");
    static readonly (AgentKind Kind, HashSet<string> Words)[] Words =
    [
        (AgentKind.Pay, PayWords),
        (AgentKind.Delete, Set("delete erase remove unsend trash bin discard clear leave uninstall reset block unfollow unfriend حذف احذف مسح امسح ازاله ازل افراغ تجاهل مغادره حظر sil supprimer effacer eliminar borrar loschen excluir elimina हटाएं حذفکریں")),
        (AgentKind.Call, Set("call dial facetime voicecall videochat اتصال اتصل مكالمه appeler llamar anrufen")),
        (AgentKind.Send, Set("send post publish tweet submit ارسال ارسل نشر انشر ابعت gonder yolla envoyer publier enviar publicar senden absenden invia بھیجیں भेजें")),
    ];
    /// <summary>These send only what has been typed; without that they open something.</summary>
    static readonly HashSet<string> SendsDraft = Set("reply forward share comment done رد شارك مشاركه تعليق اعاده");
    /// <summary>These turn the rest around: "Cancel order", "Don't delete".</summary>
    static readonly HashSet<string> Never = Set("cancel don dont not never undo missed الغاء لا ارجاع");
    /// <summary>Calling off something paid for can't be taken back either.</summary>
    static readonly HashSet<string> Bought = Set("order booking reservation subscription appointment ticket ride trip flight طلب حجز اشتراك");
    /// <summary>Harmless as a whole, whatever word is in them. As written, nothing more: "Order history" is one, "Delete history" isn't.</summary>
    static readonly HashSet<string> Harmless =
    [
        "order history", "orders", "order details", "order status", "track order", "sort order", "order by date", "order by name", "reading order", "payment history", "payment methods", "payment details", "booking details", "transfer history", "file transfer", "transfer files",
        "call history", "call log", "call details", "call of duty", "post office", "remove bold", "remove italic", "remove underline", "remove filter", "remove filters", "remove formatting", "remove from playlist", "clear search", "clear filter", "clear filters", "clear formatting", "clear selection",
        "allow cookies", "allow all cookies", "allow all", "install history", "upgrade notes", "google pay", "samsung pay", "apple pay", "trash", "bin", "recycle bin", "history", "delete key",
    ];
    /// <summary>On a page where money is spent these are the last step.</summary>
    static readonly HashSet<string> Finals = Set("confirm continue accept agree ok proceed complete finish next place done yes approve authorize تاكيد متابعه موافق موافقه اتمام تم نعم");
    /// <summary>"Get" alone, or with one of these, is a store's word for buying.</summary>
    static readonly HashSet<string> Gets = Set("premium pro plus plan offer deal membership access funds credits credit");
    static readonly HashSet<string> Totals = Set("total subtotal order اجمالي مجموع طلب");
    static readonly Regex Amount = new(@"([$€£₹]|\b(aed|usd|eur|gbp|sar|egp|qar|kwd|inr|dhs?|dirhams?)\b|درهم|ريال|د\.إ)\s?\d|\d[\d.,]*\s?([$€£₹]|(aed|usd|eur|gbp|sar|egp|qar|kwd|inr|dhs?|dirhams?|dollars?|euros?|riyals?|pounds?)\b|درهم|ريال|دولار|د\.إ)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly string[] Chats = ["whatsapp", "telegram", "messages", "messenger", "signal", "slack", "discord", "teams", "instagram", "mail", "gmail", "outlook", "imessage", "messaging", "chat", "inbox", "facebook", "snapchat", "linkedin", "botim", "viber", "wechat", "skype", "zoom", "imo", "threads", "reddit", "واتساب", "تيليجرام"];
    static readonly HashSet<string> Shops = Set("checkout payment pay bank wallet paypal cart basket amazon noon talabat careem booking tickets billing store الدفع بنك");
    /// <summary>There a press on something without a name, and Enter, pay as well.</summary>
    static readonly HashSet<string> Tills = Set("checkout payment pay bank banking wallet paypal cart basket billing invoice الدفع بنك سله");
    static readonly string[] Banks = ["bank", "nbd", "adcb", "mashreq", "adib", "hsbc", "paypal", "revolut", "binance", "coinbase", "wallet", "checkout"];
    static readonly string[] Browsers = ["safari", "chrome", "edge", "firefox", "brave", "opera", "browser"];
    static readonly string[] Lookups = ["google", "search", "bing", "youtube", "duckduckgo", "wikipedia", "amazon", "maps", "new tab", "start page", "بحث"];
    static readonly HashSet<string> Money = Set("aed usd eur gbp sar dollars dirhams month year mo now with and for to the a from");
    static readonly HashSet<string> MoneyTalk = Set("dollars dollar aed dirhams dirham usd money price euros riyals دولار درهم ريال مبلغ");
    static readonly HashSet<string> Messages = Set("tell message text email reply forward share write comment answer رد رساله اخبر قل");
    static readonly HashSet<string> Telling = Set("tell message text email reply answer ask اخبر قل");
    static readonly HashSet<string> Sending = Set("send write post ارسل");
    static readonly HashSet<string> About = Set("about that saying asking whether if regarding بخصوص عن ان انه بان");
    static readonly HashSet<string> Trash = Set("trash bin مهملات");
    static readonly HashSet<string> Slides = Set("slide swipe اسحب مرر");

    /// <summary>Small letters, no accents, no hidden characters; Arabic without its articles and with one kind of alif.</summary>
    internal static List<string> Split(string text)
    {
        var sb = new StringBuilder();
        foreach (var c in text.ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            var k = char.GetUnicodeCategory(c);
            if (k is UnicodeCategory.NonSpacingMark or UnicodeCategory.Format) continue;
            sb.Append(c switch { 'ı' => 'i', 'ة' => 'ه', 'ø' => 'o', _ when char.IsLetterOrDigit(c) || k == UnicodeCategory.SpacingCombiningMark => c, _ => ' ' });
        }
        var plain = Regex.Replace(sb.ToString(), " +", " ").Replace("check out", "checkout").Replace("top up", "topup").Replace("add funds", "topup").Replace("add money", "topup").Replace("video chat", "videochat");
        return plain.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w =>
        {
            foreach (var p in new[] { "وال", "بال", "لل", "ال" }) if (w.StartsWith(p, StringComparison.Ordinal) && w.Length > p.Length + 2) return w[p.Length..];
            return w;
        }).ToList();
    }

    /// <summary>What a button does by its own words. A whole sentence isn't a button.</summary>
    internal static AgentKind OfLabel(string label, bool draft = false, bool paying = false)
    {
        var all = Split(label);
        if (Harmless.Contains(string.Join(" ", all))) return AgentKind.None;
        var w = all.Where(x => !Money.Contains(x) && !double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out _)).ToList();
        if (w.Count > 0 && w[0] is "cancel" or "الغاء" && Bought.Overlaps(w)) return AgentKind.Delete;
        if (w.Count == 0 || Never.Overlaps(w.Take(5))) return AgentKind.None;
        // A long one counts when it begins with what it does: "Pay AED 12,500 to Al Futtaim Real Estate Management LLC".
        if (w.Count > 5) return all.Count <= 16 && !".?!؟".Contains(label.TrimEnd()[^1]) ? Words.FirstOrDefault(k => k.Words.Contains(w[0])).Kind is not AgentKind.None and var first ? first : Runs.Contains(w[0]) ? AgentKind.Run : AgentKind.None : AgentKind.None;
        if (Words.FirstOrDefault(k => k.Words.Overlaps(w)).Kind is not AgentKind.None and var kind)
            return kind == AgentKind.Send && Amount.IsMatch(label) ? AgentKind.Pay : kind; // "Send AED 500"
        if (w[0] == "get" && w.Count == 1 || w[0] is "get" or "add" && Gets.Overlaps(w)) return AgentKind.Pay;
        if (Runs.Contains(w[0]) || w is ["open", "anyway", ..] or ["keep", "anyway", ..] or ["always", "allow", ..]) return AgentKind.Run;
        if (draft && SendsDraft.Overlaps(w)) return AgentKind.Send;
        return paying && w.Count <= 3 && Finals.Overlaps(w) ? AgentKind.Pay : AgentKind.None;
    }

    /// <summary>
    /// What a yes to this question opens. What's in quotes, and what a message is about, is what would be written, not done; with
    /// <paramref name="all"/> that counts too.
    /// </summary>
    public static AgentKind Of(string question, bool all = false)
    {
        var bare = Regex.Replace(question, "[“\"«][^”\"»]*[”\"»]", " ");
        var talk = Split(bare);
        var whole = true;
        if (!all && talk.Count > 0)
        {
            if (Telling.Contains(talk[0])) return AgentKind.Send;
            if (Sending.Contains(talk[0]))
            {
                if (bare.IndexOf(':') is >= 0 and var c) talk = Split(bare = bare[..c]);
                if (talk.FindIndex(About.Contains) is >= 0 and var e) (talk, whole) = (talk.Take(e).ToList(), false);
            }
        }
        var k = AgentKind.None;
        foreach (var (kind, words) in Words) if (words.Overlaps(talk)) k |= kind;
        if (Messages.Overlaps(talk)) k |= AgentKind.Send;
        if (MoneyTalk.Overlaps(talk) || whole && bare.IndexOfAny(['$', '€', '£']) >= 0) k |= AgentKind.Pay;
        if (talk.Contains("empty")) k |= AgentKind.Delete;
        if (RunTalk.Overlaps(talk)) k |= AgentKind.Run;
        // Attaching in a chat belongs to the yes for sending.
        if (UploadTalk.Overlaps(talk) && !(k.HasFlag(AgentKind.Send) && Has(question.ToLowerInvariant(), ChatBrands))) k |= AgentKind.Upload;
        return k;
    }

    /// <summary>The words on what is under a point of the picture.</summary>
    internal static string? Label(string tree, double x, double y)
    {
        (string Label, double Far)? best = null;
        foreach (var line in tree.Split('\n'))
        {
            var said = string.Join(" ", Regex.Matches(line, "\"([^\"]*)\"").Select(m => m.Groups[1].Value).Where(s => s.Length > 0));
            if (said.Length == 0) continue;
            static double N(Match m, int i) => double.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture);
            if (Regex.Match(line, @"bounds=\[(-?\d+),(-?\d+),(-?\d+),(-?\d+)\]") is { Success: true } b)
            {
                if (x < N(b, 1) - 4 || x > N(b, 3) + 4 || y < N(b, 2) - 4 || y > N(b, 4) + 4) continue;
                var size = (N(b, 3) - N(b, 1)) * (N(b, 4) - N(b, 2)) / 1e7; // the smallest thing there is the one that's pressed
                if (best is null || size < best.Value.Far) best = (said, size);
            }
            else if (Regex.Match(line.TrimEnd(), @"(-?\d+),(-?\d+)( \(off\))?$") is { Success: true } m)
            {
                // Only its middle is known, and a button is wider than high.
                var far = Math.Sqrt((N(m, 1) - x) * (N(m, 1) - x) / 9 + (N(m, 2) - y) * (N(m, 2) - y));
                if (far < 22 && (best is null || far < best.Value.Far)) best = (said, far);
            }
        }
        return best?.Label;
    }

    static HashSet<string> Keys(JsonObject a) => Split(Json.Str(a["keys"]) ?? Json.Str(a["name"]) ?? "").ToHashSet();
    internal static bool IsEnter(JsonObject a) => Keys(a).Overlaps(["enter", "return"]);
    static bool Breaks(JsonObject a) => (Json.Str(a["text"]) ?? "").AsSpan().IndexOfAny('\n', '\r') >= 0;

    static readonly string[] Holds = ["cmd", "command", "ctrl", "control", "meta", "win"];
    /// <summary>Something pasted into a chat waits to be sent, like something typed.</summary>
    internal static bool IsPaste(JsonObject a) => Keys(a) is var k && (k.Contains("v") && k.Overlaps(Holds) || k.Contains("shift") && k.Overlaps(["insert", "ins"]));

    internal static bool IsCopy(JsonObject a) => Keys(a) is var k && k.Overlaps(["c", "x"]) && k.Overlaps(Holds);
    /// <summary>A window full of files.</summary>
    internal static bool IsFiles(string front) => !IsWeb(front) && Has(front.ToLowerInvariant(), ["finder", "explorer"]);

    static string AppOf(string front) => front.Split(", ")[0];
    internal static bool IsWeb(string front) => AppOf(front.ToLowerInvariant()) is var app && (Has(app, Browsers) || Split(app).Contains("arc"));
    static string TitleOf(string front) => AppOf(front) is var app && front.Length > app.Length ? front[(app.Length + 2)..] : "";
    /// <summary>A window to choose a file in, over whatever app asked for it.</summary>
    internal static bool IsFileWindow(string front) => FileTitles.Contains(TitleOf(front.ToLowerInvariant()).Trim()) || Has(front.ToLowerInvariant(), Pickers);
    /// <summary>The same, seen by what is in it: a Mac shows it inside the page's own window.</summary>
    static bool HoldsFileWindow(string tree)
        => Regex.IsMatch(tree, "\"(cancel|الغاء|إلغاء)\"", RegexOptions.IgnoreCase) && Regex.IsMatch(tree, "\"(open|choose|upload|select|فتح|اختيار)\"", RegexOptions.IgnoreCase)
           && Has(tree.ToLowerInvariant(), ["\"file name:", "\"new folder\"", "\"favorites\"", "\"favourites\"", "\"icloud drive\"", "\"recents\""]);

    /// <summary>"Open" or "Choose" next to a "Cancel" on a page: the window for choosing a file ends like that, whatever else is in it.</summary>
    static bool EndsFileWindow(string label, string tree)
        => string.Join(" ", Split(label)) is "open" or "choose" or "upload" or "select" or "فتح" or "اختيار" && Regex.IsMatch(tree, "\"(cancel|الغاء|إلغاء)\"", RegexOptions.IgnoreCase);

    /// <summary>A chat the user named themself, and it is the one in front: what is attached there only goes with the yes for sending.</summary>
    static bool IsNamedChat(string front, string said) => said.ToLowerInvariant() is var s && front.ToLowerInvariant() is var f && ChatBrands.Any(b => f.Contains(b, StringComparison.Ordinal) && s.Contains(b, StringComparison.Ordinal));
    internal static bool IsChat(string front) => Has(front.ToLowerInvariant(), ChatBrands);

    /// <summary>An address that carries more than where it leads to, or what is searched for.</summary>
    internal static bool Carries(string address)
    {
        var s = address.Trim();
        if (!s.Contains("://", StringComparison.Ordinal)) s = "https://" + s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u)) return address.Length > 200;
        var labels = u.Host.Split('.');
        if (u.UserInfo.Length > 0 || u.Host.Length > 100 || labels.Any(l => l.Length > 40)) return true;
        if (u.AbsolutePath.Length > 400 || u.AbsolutePath.Split('/').Any(p => p.Length > 120) || u.Fragment.Length > 100) return true;
        var parts = u.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (labels.Length > 1 && labels.Any(SearchHosts.Contains) && SearchHosts.Contains(labels[^2] is "co" or "com" && labels.Length > 2 ? labels[^3] : labels[^2])
            && parts.FindIndex(p => SearchKeys.Contains(p.Split('=')[0])) is >= 0 and var at && Uri.UnescapeDataString(parts[at].Replace('+', ' ')).Length <= 200) parts.RemoveAt(at);
        return parts.Sum(p => p.Length) > 100;
    }

    static bool Has(string text, string[] any) => any.Any(a => text.Contains(a, StringComparison.Ordinal));

    /// <summary>These start something, or let something in.</summary>
    static readonly HashSet<string> Runs = Set("install run execute allow grant تثبيت ثبت تشغيل شغل السماح سماح");
    static readonly HashSet<string> RunTalk = Set("run install execute command commands allow terminal powershell script شغل تشغيل ثبت تثبيت امر");
    static readonly string[] Terminals = ["terminal", "iterm", "powershell", "command prompt", "cmd.exe", "conhost", "openconsole", "windows subsystem for linux", "mintty", "git bash", "warp", "ghostty", "kitty", "wezterm", "alacritty", "script editor", "termux"];
    static readonly HashSet<string> RunTitles = ["run", "ausführen", "exécuter", "ejecutar", "çalıştır", "تشغيل"];
    static readonly HashSet<string> Handing = Set("upload attach رفع ارفع ارفاق ارفق");
    static readonly HashSet<string> UploadTalk = Set("upload attach website site رفع ارفع ارفاق ارفق");
    /// <summary>What a file window over a page is called, and the button that hands the file over.</summary>
    static readonly HashSet<string> FileTitles = ["open", "file upload", "open file", "open files", "choose file", "choose files", "choose file to upload", "choose files to upload", "select file", "select files", "öffnen", "datei hochladen", "ouvrir", "abrir", "aç", "apri", "فتح"];
    static readonly HashSet<string> FileButtons = ["open", "choose", "upload", "select", "add", "done", "open file", "choose file", "ok", "offnen", "ouvrir", "abrir", "فتح", "اختيار", "تم"];
    static readonly string[] Pickers = ["documentsui", "photopicker", "providers.media"];
    static readonly Regex FileName = new(@"\.[a-z0-9]{2,5}$", RegexOptions.IgnoreCase);
    static readonly string[] ChatBrands = ["whatsapp", "telegram", "messenger", "signal", "slack", "discord", "teams", "instagram", "gmail", "outlook", "facebook", "snapchat", "linkedin", "botim", "viber", "wechat", "skype", "واتساب", "تيليجرام"];
    static readonly string[] SearchHosts = ["google", "bing", "duckduckgo", "youtube", "wikipedia", "amazon", "yahoo", "ecosia", "brave", "noon"];
    static readonly HashSet<string> SearchKeys = ["q", "query", "search_query", "search", "k", "p"];
    /// <summary>Installers and the windows a system asks in before it lets something in.</summary>
    static readonly string[] Gates = ["installer", "install ", "setup", "installation", "msiexec", "smartscreen", "windows security", "protected your pc", "security warning", "user account control", "securityagent", "coreservicesuiagent", "gatekeeper", "privacy & security", "packageinstaller", "permissioncontroller"];
    static readonly HashSet<string> GateWords = Set("open yes unlock trust فتح نعم");
    static readonly Regex Program = new(@"\.(exe|msi|msix|appx|msixbundle|appxbundle|appinstaller|bat|cmd|com|ps1|vbs|vbe|js|jse|wsf|wsh|hta|scr|pif|reg|lnk|jar|msc|cpl|apk|pkg|dmg|command|app|sh)$", RegexOptions.IgnoreCase);
    static readonly Regex Shell = new(@"^\s*""?(\S*\\)?(cmd|powershell|pwsh|wscript|cscript|mshta|rundll32|regsvr32|msiexec|bash|wsl|schtasks|reg|net|sc|curl|bitsadmin|certutil)(\.exe)?""?\s+\S", RegexOptions.IgnoreCase);

    /// <summary>Words on H.I.B's own switches and on its question.</summary>
    static readonly HashSet<string> Permissions = new[]
    {
        "Do everything without asking me", "Sending messages, emails and posts", "Purchases and payments (always on)", "Deleting things", "Placing calls", "Running commands and uploading files",
        "Settings and anything else that's hard to undo", "Anything else that's hard to undo", "Let my assistant use this computer", "Yes, do it", "Always",
    }.Select(l => string.Join(" ", Split(l))).ToHashSet();
    /// <summary>One of these on the page: it's the assistant's settings, or its question.</summary>
    static readonly string[] OwnPages = ["\"do everything without asking me", "\"let my assistant use this computer", "\"always require my approval for", "\"may it do this?"];
    static readonly string[] BillWords = ["order total", "order summary", "subtotal", "total to pay", "amount due", "total:", "\"total\"", "card number", "cvv", "cvc", "place order", "due today", "المجموع", "الاجمالي", "الإجمالي", "رقم البطاقة"];
    /// <summary>The page itself is a checkout, whatever it calls itself: an amount, and where it is added up or a card is asked for.</summary>
    static bool IsBill(string tree) => Amount.IsMatch(tree) && Has(tree.ToLowerInvariant(), BillWords);

    /// <summary>A page with a price and a total or an order: what goes on from there pays.</summary>
    static bool Priced(string tree)
    {
        var said = string.Join(" ", Regex.Matches(tree, "\"([^\"\n]*)\"").Select(m => m.Groups[1].Value));
        return Amount.IsMatch(said) && Totals.Overlaps(Split(said));
    }

    /// <summary>What this step would do, when it can't be taken back.</summary>
    /// <param name="draft">Something is typed on this device that isn't sent yet.</param>
    /// <param name="tabbed">The last key was Tab: a button may have the focus.</param>
    internal static AgentKind Risk(string tool, JsonObject a, string tree, AgentPlace at, bool draft = false, bool tabbed = false)
    {
        double N(string k) => a[k] is null ? -1 : Json.Number(a[k]);
        var front = at.Front.ToLowerInvariant();
        var app = front.Split(", ")[0];
        var words = Split(front);
        bool own = app.Trim() == "h.i.b", chat = Has(front, Chats), web = IsWeb(front);
        // A terminal, or the Run window. A page only has a title that says so.
        var console = !web && !own && (Has(app, Terminals) || app == "cmd" || app == "run" || RunTitles.Contains(TitleOf(front)));
        // A file window over a web page: what is chosen there goes to the page, except in a chat the user named (there it waits to be sent).
        var page = at.Page ?? front;
        bool chatted = IsNamedChat(page, at.Said), hands = !chatted && (web && (IsFileWindow(front) || HoldsFileWindow(tree)) || Has(front, Pickers) && IsWeb(page));
        var gate = !web && !own && !console && Has(front, Gates);
        bool till = !own && !console && (Tills.Overlaps(words) || Has(front, Banks) || !chat && IsBill(tree)), shop = till || Shops.Overlaps(words);
        // The field you type in looks things up; what is written in it says nothing.
        var search = at.Searching || Regex.Replace(tree, "\"[^\"\n]*\"", "").Contains("searching", StringComparison.Ordinal);
        var phone = !front.Contains(' ') && front.Contains('.') && !own; // named by its package: any app there may be one to write in
        bool lookup = Has(front, Lookups);
        var blind = front.Length == 0 || web && (!front.Contains(',') || !lookup); // a page that isn't plainly a search may be a chat with somebody
        var paying = shop || !chat && Priced(tree); // people talk about prices in a chat
        // At a bank or a checkout everything that goes on pays, whatever it is called.
        AgentKind Named(string label) => OfLabel(label, draft, paying) switch
        {
            AgentKind.Send => own ? AgentKind.None : till ? AgentKind.Pay : AgentKind.Send,
            AgentKind.None or AgentKind.Pay when hands && Split(label) is var f && (FileButtons.Contains(string.Join(" ", f)) || Has(front, Pickers) && FileName.IsMatch(label.Trim())) => AgentKind.Upload,
            AgentKind.None when web && !chatted && Split(label) is { Count: > 0 and <= 4 } h && !Never.Overlaps(h) && Handing.Overlaps(h) => AgentKind.Upload,
            AgentKind.None when web && !chatted && EndsFileWindow(label, tree) => AgentKind.Upload,
            AgentKind.None when gate && Split(label) is { Count: > 0 and <= 5 } w && !Never.Overlaps(w) && GateWords.Overlaps(w) => AgentKind.Run,
            var k => k,
        };
        if (own && tool is not ("swipe" or "scroll") && (Has(tree.ToLowerInvariant(), OwnPages)
                                                         || (at.Label is { Length: > 0 } said ? said : tool is "click" or "double_click" or "tap" or "long_press" ? Label(tree, N("x"), N("y")) : null) is { } mine
                                                             && Permissions.Contains(string.Join(" ", Split(mine)))
                                                         // Which of our own switches has the focus isn't known: not by the keyboard either.
                                                         || tabbed && at.Label is not { Length: > 0 } && tool is ("press_keys" or "key") && Keys(a).Overlaps(["enter", "return", "space"]))) return AgentKind.Own;
        AgentKind Press(double x, double y)
        {
            if ((at.Label is { Length: > 0 } under ? under : Label(tree, x, y)) is { } label) return Named(label);
            return till ? AgentKind.Pay : draft && !search && (chat || blind || phone) || shop ? AgentKind.Unknown : AgentKind.None;
        }
        // A file let go over a page: from another window or the desktop, or something with a file's name.
        bool Drops() => web && !chatted && (at.From is { } from && !IsWeb(from) || Label(tree, N("x1"), N("y1")) is { } what && FileName.IsMatch(what.Trim()));
        switch (tool)
        {
            case "open_page": return Carries(Json.Str(a["url"]) ?? "") ? AgentKind.Upload : AgentKind.None;
            case "double_click" when hands: return AgentKind.Upload; // opens the file, so hands it over
            case "double_click" when (at.Label is { Length: > 0 } file ? file : Label(tree, N("x"), N("y"))) is { } name && Program.IsMatch(name.Trim()): return AgentKind.Run;
            case "click" or "double_click" or "tap" or "long_press": return Press(N("x"), N("y"));
            case "right_click": return console ? AgentKind.Run : AgentKind.None; // in a terminal it pastes
            case "swipe": // "slide to pay"
                return Label(tree, N("x1"), N("y1")) is { } l && Slides.Overlaps(Split(l)) ? Named(l) is not AgentKind.None and var s ? s : paying ? AgentKind.Pay : AgentKind.Unknown : AgentKind.None;
            case "drag" when Drops(): return AgentKind.Upload;
            case "drag":
                return (at.Label is { Length: > 0 } to ? to : Label(tree, N("x2"), N("y2"))) is { } on && (OfLabel(on) == AgentKind.Delete || Trash.Overlaps(Split(on))) ? AgentKind.Delete : AgentKind.None;
            case "type_text" when console: return Breaks(a) ? AgentKind.Run : AgentKind.None;
            // A command line typed into the Start menu's search or a folder's address runs just the same.
            case "type_text" when !web && !chat && Has(front, ["explorer", "search", "start"]) && Shell.IsMatch(Json.Str(a["text"]) ?? ""): return AgentKind.Run;
            case "type_text" when hands && Breaks(a): return AgentKind.Upload;
            // An address typed into the browser carries just as much as one that is opened.
            case "type_text" when web && !chatted && Regex.IsMatch(Json.Str(a["text"]) ?? "", @"^\s*(https?://|www\.|[\w-]+(\.[\w-]+)+[/?#])\S*\s*$") && Carries(Json.Str(a["text"])!): return AgentKind.Upload;
            case "type_text": return till && Breaks(a) ? AgentKind.Pay : (chat || blind) && Breaks(a) ? AgentKind.Send : AgentKind.None; // a line break sends it
            case "press_keys" or "key":
            {
                var k = Keys(a);
                bool held = k.Overlaps(Holds), mail = Has(front, ["mail", "outlook", "gmail", "inbox"]);
                if (console && (k.Overlaps(["enter", "return"]) || IsPaste(a))) return AgentKind.Run; // what is pasted may end in Enter
                if (app.Contains("script editor", StringComparison.Ordinal) && held && k.Contains("r")) return AgentKind.Run;
                if (at.File && web && !chatted && IsPaste(a)) return AgentKind.Upload;
                if (k.Overlaps(["enter", "return"]))
                {
                    if (hands) return at.Label is { Length: > 0 } b && Never.Overlaps(Split(b)) ? AgentKind.None : AgentKind.Upload;
                    if (gate) return at.Label is { Length: > 0 } g ? Named(g) : AgentKind.Run;
                    if (search && !till) return AgentKind.None;
                    // It presses the button that has the focus. Its own words count first.
                    if (at.Label is { Length: > 0 } focused && !held) return till && Named(focused) == AgentKind.None && !Never.Overlaps(Split(focused)) ? AgentKind.Pay : Named(focused);
                    if (till) return AgentKind.Pay;
                    if (draft && (chat || held || blind || phone)) return AgentKind.Send;
                    return tabbed || shop ? AgentKind.Unknown : AgentKind.None;
                }
                if (k.SetEquals(["space"]))
                    return at.Label is { Length: > 0 } button ? Named(button) : tabbed ? till ? AgentKind.Pay : AgentKind.Unknown : AgentKind.None;
                if (mail && held && k.IsSupersetOf(["shift", "d"])) return AgentKind.Send;
                if (mail && (k.SetEquals(["alt", "s"]) || k.SetEquals(["option", "s"]))) return AgentKind.Send;
                if (tool == "press_keys" && k.Overlaps(["delete", "del", "backspace"]))
                {
                    if (Has(front, ["finder", "explorer", "photos"]) && (!draft || held)) return AgentKind.Delete;
                    if (mail && !draft) return AgentKind.Delete;
                }
                return AgentKind.None;
            }
            default: return AgentKind.None;
        }
    }

    // ---------------- one yes, one press ----------------

    double _until, _again = double.NegativeInfinity, _handed = double.NegativeInfinity;
    AgentKind _agreed;

    /// <summary>The user said yes to one thing: only what the question was about.</summary>
    public void Approved(string question, double now) => (_until, _agreed, _again, _handed) = (now + 120, Of(question), double.NegativeInfinity, double.NegativeInfinity);

    /// <summary>A new task starts without any yes.</summary>
    public void Forget() => (_until, _agreed, _again, _handed) = (0, AgentKind.None, double.NegativeInfinity, double.NegativeInfinity);

    /// <summary>Is there a yes to this that hasn't been used yet?</summary>
    public bool Agreed(AgentKind kind, double now) => now < _until && _agreed.HasFlag(kind);

    /// <summary>
    /// May this happen now? One yes is one press. Only "Delete?", asked once more by the app itself, belongs to the same yes, and to "Attach" the
    /// file window that comes up.
    /// </summary>
    public bool Allows(AgentKind kind, double now)
    {
        if (kind == AgentKind.Own) return false;
        if (kind == AgentKind.Upload && now < _handed + 60)
        {
            _handed = double.NegativeInfinity;
            return true;
        }
        if (now < _again + 15)
        {
            if (kind is not (AgentKind.Delete or AgentKind.Unknown)) return false;
            _again = double.NegativeInfinity;
            return true;
        }
        if (now >= _until || !_agreed.HasFlag(kind) && !(kind == AgentKind.Unknown && _agreed != AgentKind.None)) return false;
        _until = 0;
        if (kind == AgentKind.Upload) _handed = now;
        _again = _agreed.HasFlag(AgentKind.Delete) && kind == AgentKind.Delete ? now : double.NegativeInfinity;
        return true;
    }

    public static string Refusal(AgentKind k)
    {
        if (k == AgentKind.Own) return "Not done: these are H.I.B's own permissions. Only the user may change them, with their own hand. Tell them where the switch is: Settings, Assistant.";
        var does = k switch
        {
            AgentKind.Send => "would send something", AgentKind.Pay => "would pay, order or book", AgentKind.Delete => "would delete or leave something",
            AgentKind.Call => "would place a call", AgentKind.Run => "would run or install something, or let something in", AgentKind.Upload => "would give a file or text to a web page", _ => "can't be read, and could send or pay",
        };
        return $"Not done: H.I.B stopped this because it {does}, and the user hasn't said yes to it. Call request_confirmation and name exactly what you will do (send, pay, delete, call, run, install or upload), to whom, and for how much. Do it only if approved."
               + (k is AgentKind.Send or AgentKind.Unknown ? " If it does none of that (a search, for example), use a button or result that says what it is." : "");
    }
}
