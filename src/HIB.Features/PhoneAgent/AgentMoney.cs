// Is this press paying? Judged by the page as a person sees it, not by a list of shops: what stands beside what, is there a sum to pay, somebody
// it goes to, a card field, and is this a button that goes on? Paying is the one thing the assistant always asks for, so nothing may slip through;
// and every needless question teaches people to press Yes without reading, so an ordinary hour of shopping, chatting and mail stays quiet.
// The Mac's LiveMoney (Core/Live/LiveMoney.swift), rule by rule and in its order; both run the same list of cases (guard-cases.json). What is only
// here says "Windows".
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace HIB.Features.PhoneAgent;

/// <summary>An amount with its currency, where that is known.</summary>
internal readonly partial record struct AgentSum(double Value, string? Currency)
{
    public bool Same(AgentSum o) => Math.Abs(Value - o.Value) < 0.01 && (Currency is null || o.Currency is null || Currency == o.Currency);

    internal const string Marks = @"aed|usd|eur|gbp|sar|egp|qar|kwd|bhd|omr|inr|pkr|try|chf|cad|aud|jpy|cny|rub|us\$|dhs?|dollars?|dirhams?|euros?|riyals?|pounds?|rupees?|درهم|دراهم|دولار|ريال|جنيه|يورو|د\.إ|د\.ا|ر\.س";
    internal const string Signs = "$€£₹₺₽¥\u20C3\u20C1";
    const string Number = @"([0-9][0-9,\u00A0\u202F]*(?:\.[0-9]+)?)";
    static readonly (string Code, string[] Said)[] Codes =
    [
        ("aed", ["aed", "dh", "dhs", "dirham", "dirhams", "درهم", "دراهم", "د.إ", "د.ا", "\u20C3"]), ("usd", ["usd", "$", "us$", "dollar", "dollars", "دولار"]), ("eur", ["eur", "€", "euro", "euros", "يورو"]),
        ("gbp", ["gbp", "£", "pound", "pounds"]), ("sar", ["sar", "ر.س", "riyal", "riyals", "ريال", "\u20C1"]), ("inr", ["inr", "₹"]), ("try", ["try", "₺"]), ("rub", ["rub", "₽"]),
    ];
    [GeneratedRegex($@"([{Signs}]|(?<![\p{{L}}])(?:{Marks}))\.?\s?{Number}|{Number}\s?([{Signs}]|(?:{Marks})(?![\p{{L}}]))", RegexOptions.CultureInvariant)] private static partial Regex Near();
    [GeneratedRegex(@"(?<![0-9.,:/-])([0-9]{1,3}(?:,[0-9]{3})+(?:\.[0-9]{1,2})?|[0-9]+\.[0-9]{2})(?![0-9:/%]|\.[0-9])", RegexOptions.CultureInvariant)] private static partial Regex Bare();
    [GeneratedRegex($@"^(?:[{Signs}]|{Marks})\.?$", RegexOptions.CultureInvariant)] private static partial Regex OnlyMark();
    [GeneratedRegex($"^(?:{Marks})$", RegexOptions.CultureInvariant)] private static partial Regex OnlyWord();

    public static string? Code(string s)
    {
        var k = s.ToLowerInvariant().Trim();
        return Codes.FirstOrDefault(c => c.Said.Contains(k)).Code ?? (k.Length == 3 ? k : null);
    }

    /// <summary>A piece that is nothing but a currency; "" when it's one nobody knows better.</summary>
    internal static string? Mark(string s) => s.Length <= 8 && OnlyMark().IsMatch(s.ToLowerInvariant()) ? Code(s) ?? "" : null;
    internal static bool IsMark(string word) => word.Length <= 8 && OnlyWord().IsMatch(word);

    internal static double? Read(string s) => double.TryParse(string.Concat(s.Where(c => char.IsAsciiDigit(c) || c == '.')), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    /// <summary>"$500", "AED 1,000.00", "40 dirhams", "٢٤٠ د.إ". With <paramref name="loose"/> also "5,000.00" alone.</summary>
    public static List<AgentSum> All(string s, bool loose = false)
    {
        var t = AgentPage.Digits(s).ToLowerInvariant();
        var l = new List<AgentSum>();
        foreach (Match m in Near().Matches(t))
            if (Read((m.Groups[2].Success ? m.Groups[2] : m.Groups[3]).Value) is { } v) l.Add(new(v, Code((m.Groups[1].Success ? m.Groups[1] : m.Groups[4]).Value)));
        if (l.Count == 0 && loose)
            foreach (Match m in Bare().Matches(t))
                if (Read(m.Groups[1].Value) is { } v) l.Add(new(v, null));
        return l;
    }
}

/// <summary>One thing on the screen: its words and where it stands.</summary>
internal sealed partial record AgentPiece(string Text, string Role, double? X, double? Y, double Near)
{
    [GeneratedRegex("\"([^\"]*)\"")] private static partial Regex Quoted();
    [GeneratedRegex(@"bounds=\[(-?[0-9]+),(-?[0-9]+),(-?[0-9]+),(-?[0-9]+)\]")] private static partial Regex Bounds();
    [GeneratedRegex(@"(-?[0-9]+),(-?[0-9]+)( \(off\))?$")] private static partial Regex Middle();

    static AgentPiece? Of(string line)
    {
        var said = Quoted().Matches(line).Select(m => m.Groups[1].Value).Where(s => s.Length > 0).ToList();
        if (said.Count == 0) return null;
        var role = string.Concat(line.SkipWhile(c => !char.IsLetter(c)).TakeWhile(char.IsLetter)).ToLowerInvariant();
        double N(Match m, int i) => double.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture);
        var text = string.Join(" ", said);
        if (Bounds().Match(line) is { Success: true } b) return new(text, role, (N(b, 1) + N(b, 3)) / 2, (N(b, 2) + N(b, 4)) / 2, Math.Max(14, (N(b, 4) - N(b, 2)) / 2));
        return Middle().Match(line) is { Success: true } p ? new(text, role, N(p, 1), N(p, 2), 14) : new(text, role, null, null, 0);
    }

    public static List<AgentPiece> All(string tree)
        => tree.Split((char[])['\n', '\r'], StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith("In front:", StringComparison.Ordinal)).Select(l => Of(l.TrimEnd())).OfType<AgentPiece>().ToList();

    public bool Beside(AgentPiece o) => Y is { } y && o.Y is { } b && Math.Abs(y - b) <= Math.Max(Near, o.Near);
}

/// <summary>The page or app in front, as far as money goes.</summary>
internal sealed partial class AgentPage
{
    static HashSet<string> Set(string words) => AgentGuard.Set(words);

    public string App { get; }
    public bool Browser { get; }
    public bool Chat { get; }
    public bool Quiet { get; }
    public bool Lookup { get; }
    public bool Store { get; }
    public bool Tube { get; }
    /// <summary>An amount stands somewhere.</summary>
    public bool Priced { get; }
    /// <summary>A card or payee is asked for.</summary>
    public bool Card { get; }
    /// <summary>There is a sum to pay.</summary>
    public bool Sum { get; }
    /// <summary>The page is a checkout or moves money by its name.</summary>
    public bool Till { get; }
    public bool Cart { get; }
    /// <summary>A bank or a wallet: looking around in it is no payment.</summary>
    public bool Bank { get; }
    /// <summary>By the month: a subscription.</summary>
    public bool Monthly { get; }
    /// <summary>Card details themselves.</summary>
    public bool Number { get; }
    /// <summary>A plan to buy.</summary>
    public bool Plan { get; }
    /// <summary>An amount standing by itself, and nothing to write a letter in: money is what gets sent here.</summary>
    public bool Alone { get; }
    /// <summary>Only a choice of plans: "Next" is still looking.</summary>
    public bool Soft { get; }
    /// <summary>Here everything that goes on is the last step.</summary>
    public bool Strong => Till || Card || Sum && !Cart;

    /// <summary>Arabic and Persian digits as ours.</summary>
    internal static string Digits(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s) sb.Append(c switch { >= '\u0660' and <= '\u0669' => (char)(c - 0x660 + '0'), >= '\u06F0' and <= '\u06F9' => (char)(c - 0x6F0 + '0'), '\u066B' => '.', '\u066C' => ',', _ => c });
        return sb.ToString();
    }

    // ---------------- what stands beside what ----------------

    [GeneratedRegex(@"^[0-9][0-9,. ]*$")] private static partial Regex OnlyNumber();

    /// <summary>Every amount with the piece it stands in. "AED" and "5,000.00" side by side are one.</summary>
    internal static List<(AgentSum Sum, int At)> Sums(List<AgentPiece> p, bool loose = false)
    {
        var all = new List<(AgentSum, int)>();
        for (var i = 0; i < p.Count; i++)
        {
            var a = p[i];
            var own = AgentSum.All(a.Text);
            if (own.Count > 0) { all.AddRange(own.Select(s => (s, i))); continue; }
            var t = Digits(a.Text).Trim();
            if (OnlyNumber().IsMatch(t) && AgentSum.Read(t) is { } v)
            {
                (string Mark, double Far)? by = null;
                for (var j = 0; j < p.Count; j++)
                {
                    if (j == i || !(p[j].Y is null ? Math.Abs(j - i) == 1 : p[j].Beside(a) && Math.Abs(p[j].X!.Value - (a.X ?? 0)) < 260) || AgentSum.Mark(p[j].Text) is not { } mark) continue;
                    var far = Math.Abs((p[j].X ?? 0) - (a.X ?? 0));
                    if (by is null || far < by.Value.Far) by = (mark, far);
                }
                if (by is { } b) { all.Add((new(v, b.Mark.Length == 0 ? null : b.Mark), i)); continue; }
            }
            if (loose) all.AddRange(AgentSum.All(a.Text, loose: true).Select(s => (s, i)));
        }
        return all;
    }

    const RegexOptions Any = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"(?<![\p{L}])(order total|grand total|total to pay|total|amount due|due today|you(?:'|’)?(?: wi)?ll pay|you pay|you send|to pay|amount|الإجمالي|الاجمالي|إجمالي|اجمالي|المجموع|مجموع|المبلغ)(?![\p{L}])", Any)] private static partial Regex Named();
    [GeneratedRegex("sub ?-?total|الفرعي", Any)] private static partial Regex Part();
    [GeneratedRegex(@"\d\.\d{2}(?!\d)")] private static partial Regex Cents();
    [GeneratedRegex(@"^[^\d]{0,24}\d")] private static partial Regex Soon();
    [GeneratedRegex(@"[\d\p{L}\p{Sc}] ?$")] private static partial Regex Before();
    [GeneratedRegex(@"\d[^\d]{0,5}$")] private static partial Regex JustBefore();

    /// <summary>What has to be paid, where the page names it: "Total" with its amount in it or beside it.</summary>
    internal static List<AgentSum> Due(List<AgentPiece> p, List<(AgentSum Sum, int At)> sums, bool sub)
    {
        var all = new List<AgentSum>();
        for (var i = 0; i < p.Count; i++)
        {
            var t = p[i].Text;
            if (t.Length >= 120 || Named().Match(t) is not { Success: true } m || !sub && Part().IsMatch(t)) continue;
            string after = t[(m.Index + m.Length)..], before = t[..m.Index];
            var here = AgentSum.All(after, loose: !sub || Cents().IsMatch(after)); // "Total ratings 1,204" is no sum
            if (here.Count > 0)
            {
                if (Soon().IsMatch(after) || AgentSum.Signs.Contains(after[0])) all.Add(here[0]);
                continue;
            }
            if (Before().IsMatch(before) && JustBefore().IsMatch(before) && AgentSum.All(before) is [.., var last]) { all.Add(last); continue; } // "$120 total"
            all.AddRange(sums.Where(s => s.At != i && p[s.At].Beside(p[i]) && (p[s.At].X ?? 0) != (p[i].X ?? 0)).Select(s => s.Sum));
        }
        return all;
    }

    [GeneratedRegex("^(?:To|Pay to|Sending to|Transfer to|Recipient|Beneficiary(?: name)?|إلى|الى|المستفيد):? (.+)$", Any)] private static partial Regex PaidTo();
    [GeneratedRegex("^(?:to|pay to|sending to|transfer to|recipient|beneficiary(?: name)?|إلى|الى|المستفيد):?$", Any)] private static partial Regex PaidToBeside();

    /// <summary>Who gets it, where the page says so.</summary>
    internal static List<string> Payees(List<AgentPiece> p)
    {
        var all = new List<string>();
        for (var i = 0; i < p.Count; i++)
        {
            if (PaidTo().Match(p[i].Text) is { Success: true } m && AgentGuard.Split(m.Groups[1].Value).Count <= 6 && AgentSum.All(m.Groups[1].Value).Count == 0) all.Add(m.Groups[1].Value);
            else if (PaidToBeside().IsMatch(p[i].Text)) all.AddRange(p.Where((o, j) => j != i && o.Beside(p[i]) && AgentSum.All(o.Text, loose: true).Count == 0).Select(o => o.Text));
        }
        return all;
    }

    // ---------------- the page ----------------

    static readonly string[] Papers = ["google docs", "google sheets", "google slides", "google calendar", "notion", "- excel", "- word", "- powerpoint", "excel online"];
    static readonly string[] Tools = ["finder", "explorer", "excel", "numbers", "preview", "word", "pages", "keynote", "powerpoint", "notes", "calendar", "reminders", "music", "spotify", "photos", "textedit", "notepad", "settings", "preferences", "code", "xcode", "cursor", "maps", "acrobat", "books", "podcasts", "tv",
                                      "onenote", "calculator", "paint", "wordpad", "media player", "to do", "snipping tool"]; // the last line: Windows
    static readonly string[] Media = ["music", "spotify", "books", "podcasts", "tv", "media player"];
    static readonly string[] Searches = ["google search", "bing", "duckduckgo", "wikipedia", "youtube"];
    static readonly string[] Stores = ["app store", "microsoft store", "com.android.vending", "play store"];
    static readonly string[] MoverApps = ["paypal", "revolut", "binance", "coinbase"], BankApps = ["bank", "nbd", "adcb", "mashreq", "adib", "hsbc", "wallet"];
    static readonly HashSet<string> Plans = Set("upgrade premium ads plans pricing billing subscription checkout icloud"), Helpers = Set("chatgpt claude gemini copilot perplexity grok deepseek"), Carts = Set("cart basket bag سله عربه"),
        Movers = Set("paypal revolut binance coinbase remitly ziina payit venmo uniswap tabby tamara klarna"), PricedMovers = Set("wise exchange trading"), Banks = Set("bank banking بنك"),
        PricedBanks = Set("wallet محفظه fab wio liv dib enbd rakbank mashreq adcb nbd kraken metamask"), Pasts = Set("orders history transactions statement receipt receipts طلباتي"), Checkouts = Set("checkout payment billing"),
        Paying = Set("checkout payment billing دفع سداد"), Completing = Set("اتمام اكمال"), Buying = Set("شراء طلب"), Bills = Set("invoice pay"), Transfers = Set("transfer transfers send تحويل"),
        Fields = ["textfield", "edittext", "securetextfield", "edit", "combobox", "field"];
    [GeneratedRegex(@"(per|a|/) ?(month|mo|year|yr|week)(?![\p{L}])|monthly|yearly|annually|شهري|سنوي|شهر", RegexOptions.CultureInvariant)] private static partial Regex ByTheMonth();
    [GeneratedRegex(@"\b(your message|write a (message|comment|reply)|type a message|subject|add a comment|chat with|رسالتك|اكتب)\b", Any)] private static partial Regex Letter();
    static readonly string[] CardWords = ["card number", "cvv", "cvc", "رقم البطاقة", "رقم بطاقه"];

    static bool Is(string app, string[] any) => any.Any(t => app == t || app.EndsWith(" " + t, StringComparison.Ordinal) || app.EndsWith("." + t, StringComparison.Ordinal));

    /// <param name="front">"app, title" of the window in front.</param>
    /// <param name="tree">What is on it, one line per element.</param>
    public AgentPage(string front, string tree)
    {
        front = front.ToLowerInvariant();
        App = AgentGuard.AppOf(front);
        var titles = AgentGuard.Titles(front); // without the browser's own name behind it (Windows)
        var words = AgentGuard.Split(front).ToHashSet();
        Browser = AgentGuard.IsWeb(front);
        var p = AgentPiece.All(tree);
        var s = Sums(p);
        var body = Digits(string.Join("\n", p.Select(x => "\"" + x.Text + "\""))).ToLowerInvariant();
        bool Has(params string[] any) => any.Any(a => body.Contains(a, StringComparison.Ordinal));
        bool Ends(string name) => titles.Any(t => t.EndsWith(name, StringComparison.Ordinal));
        Priced = s.Count > 0;
        Monthly = Priced && ByTheMonth().IsMatch(body);
        // A page that sells its own plan isn't a chat or a quiet app any more.
        Plan = Priced && words.Overlaps(Plans);
        Chat = !Plan && (AgentGuard.Chatting(front) || Browser && titles.Any(t => Helpers.Overlaps(AgentGuard.Split(t))));
        Quiet = !Plan && (Browser ? Papers.Any(Ends) : Is(App, Tools));
        Number = p.Any(q => (!Chat || Fields.Contains(q.Role)) && CardWords.Any(q.Text.ToLowerInvariant().Contains));
        Lookup = Browser && !Number && Searches.Any(x => Ends(x) || Ends(x + " - search"));
        Tube = front.Contains("youtube", StringComparison.Ordinal);
        Store = Stores.Any(x => front.Contains(x, StringComparison.Ordinal));
        Cart = words.Overlaps(Carts);
        var name = Browser ? "" : App;
        var mover = words.Overlaps(Movers) || MoverApps.Any(name.Contains) || Priced && words.Overlaps(PricedMovers);
        Bank = words.Overlaps(Banks) || BankApps.Any(name.Contains) || Priced && words.Overlaps(PricedBanks);
        Alone = s.Any(x => JustAnAmount(p[x.At].Text)) && !p.Any(q => q.Role == "textarea" || q.Text.Length < 60 && Letter().IsMatch(q.Text));
        if (Quiet && !Number) return;
        if (Chat) { Card = Number; return; } // what people write to each other is no page
        var to = Payees(p).Count > 0 || Has("beneficiary", "iban", "المستفيد", "ايبان", "آيبان");
        var amount = Priced || Due(p, [], sub: true).Count > 0;
        var past = words.Overlaps(Pasts) && !words.Contains("checkout") && !words.Contains("payment");
        Card = Number || to && amount;
        Sum = !Lookup && !past && (Due(p, s, sub: true).Count > 0 || Priced && Has("order total", "order summary", "subtotal", "total to pay", "amount due", "place order", "due today", "المجموع الفرعي", "ملخص الطلب"));
        Soft = Plan && !Card && !Sum && !mover && !words.Overlaps(Checkouts);
        Till = !Lookup && (mover || Plan || words.Overlaps(Paying) || words.Overlaps(Completing) && words.Overlaps(Buying) || Priced && words.Overlaps(Bills)
                           || Bank && p.Count <= 1 && !Has("password", "log in", "login", "sign in", "user", "كلمه", "كلمة") // a bank that shows nothing readable: be careful
                           || Bank && (words.Overlaps(Transfers) || Has("\"transfer to", "\"amount\"", "\"amount to", "\"confirm transfer")));
    }

    static bool JustAnAmount(string text) => !text.Contains("from", StringComparison.OrdinalIgnoreCase) && !text.Contains("starting", StringComparison.OrdinalIgnoreCase)
        && AgentGuard.Split(text).Where(w => !AgentGuard.Money.Contains(w) && !IsNumber(w)).All(w => AgentSum.IsMark(w) || w.All(char.IsNumber) || w.Length == 1);

    static bool IsNumber(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    // ---------------- a button ----------------

    /// <summary>What asks for money by itself, said as something to do.</summary>
    static readonly HashSet<string> Verbs = Set("pay buy purchase subscribe transfer donate book reserve order renew upgrade recharge topup withdraw bid checkout "
        + "ادفع دفع اشتر اشتري شراء اطلب حول تحويل اشترك احجز جدد تجديد سدد سداد ترقيه "
        + "ode satin payer acheter commander pagar comprar bezahlen kaufen bestellen zahlungspflichtig paga acquista оплатить купить заказать भुगतान खरीदें");
    static readonly HashSet<string> VerbsAndNouns = [.. Verbs, .. Set("payment subscription donation booking reservation trial renewal autopay commande طلب اشتراك حجز odeme")];
    /// <summary>These go on with it.</summary>
    static readonly HashSet<string> Goes = Set("confirm send proceed place approve authorize request join sell continue extend boost activate swap publish yalla swipe slide valider تاكيد متابعه استمر استمرار اتمام اكمل اكمال ارسال ارسل يلا موافقه");
    /// <summary>Beside just any price these mean nothing much: a letter to the seller, the next page.</summary>
    static readonly HashSet<string> Mild = Set("send request join continue publish activate ارسال ارسل متابعه استمر استمرار");
    /// <summary>These only where it is clear that this is the end of a purchase.</summary>
    static readonly HashSet<string> Last = Set("submit complete finish next ok done yes agree موافق تم نعم التالي تالي");
    static readonly HashSet<string> Free = ["continue shopping", "continue browsing", "continue reading", "keep shopping", "buy again", "get started", "get directions", "start", "start here", "book club", "request a quote", "request info", "request a demo", "request a callback", "send feedback", "send message", "send a message", "join meeting", "join call", "join a meeting"];
    /// <summary>Lists, fields and pictures lead somewhere or take words; what they say isn't what they do. In the words of the Mac, the phone and Windows.</summary>
    static readonly HashSet<string> Passive = ["row", "cell", "outline", "textarea", "textfield", "searchfield", "edittext", "image", "imageview", "dockitem", "disclosuretriangle", "listitem", "treeitem", "dataitem", "edit", "document", "item", "field"];
    static readonly HashSet<string> Units = [.. AgentGuard.Money, .. Set("dh dhs درهم ريال دولار د ا ر س per")];
    static readonly HashSet<string> Sends = Set("send ارسل ارسال"), Gifts = Set("gift stars coins هديه"), Extras = Set("pro premium plus funds money credits credit balance"),
        Begins = Set("start restart resume begin rejoin ابدا"), Members = Set("membership plan premium subscription trial عضويه اشتراك"), Tries = Set("start try claim redeem get جرب ابدا"), Offers = Set("free trial offer it مجانا"),
        Keeps = Set("save add حفظ"), Agrees = Set("agree place obligation اوافق"), Orders = Set("order pay purchase buy طلب"), PayFirst = Set("pay buy ادفع"), Boosts = Set("confirm boost تاكيد"),
        InChat = Set("pay buy purchase donate subscribe renew topup recharge ادفع اشتري اشترك"), Rides = Set("ride pickup trip delivery driver"),
        Asks = Set("quote info information demo callback access review help support appointment sample");

    /// <summary>Does a press on this pay, or go on with paying, here?</summary>
    public bool Pays(string label, string role, HashSet<string> harmless, HashSet<string> never)
    {
        role = role.ToLowerInvariant();
        var all = AgentGuard.Split(Digits(label));
        var plain = string.Join(" ", all);
        var cost = AgentSum.All(label).Count > 0;
        if (Passive.Contains(role)) return cost && all.Count is > 0 and <= 6 && PayFirst.Contains(all[0]);
        bool text = role is "text" or "statictext", button = role != "link" && !text; // text read off the picture may be a button, or just words
        // "I agree to the terms and place my order with obligation to pay"
        if (all.Count > 16) return button && Strong && all.Count <= 40 && Orders.Overlaps(all) && Agrees.Overlaps(all);
        if (Free.Contains(plain) || (label.Contains('?') || label.Contains('؟')) && !(cost && all.Count <= 6 && button)) return false;
        if (plain is "apple pay" or "google pay" or "samsung pay") return Strong || Priced && !Chat && !Quiet;
        if (harmless.Contains(plain)) return false;
        var w = all.Where(x => !Units.Contains(x) && !IsNumber(x)).ToList();
        var media = Is(App, Media);
        if (w.Count == 0) return cost && (Store || button && !Chat && (!Quiet || media)); // a button that is a price
        var first = w[0];
        if (never.Overlaps(w.Take(5))) return false;
        if (cost && (first is "tip" or "gift" || Verbs.Contains(first) || Goes.Contains(first)) && (w.Count <= 5 || Verbs.Contains(first))) return true;
        if (Sends.Contains(first) && Gifts.Overlaps(w)) return true;
        if (first is "get" or "add" or "upgrade" && !text && w.Count <= 4 && Extras.Overlaps(w)) return true;
        // What starts free and costs later.
        if (button || Strong)
        {
            if (Begins.Contains(first) && Members.Overlaps(w)) return true;
            if ((Monthly || Plan) && w.Count <= 6 && Tries.Contains(first) && (Offers.Overlaps(w) || w.Count == 1 && first == "try")) return true;
            if ((w.Contains("autopay") || w is ["set", "up", "auto", ..]) && !w.Contains("about") && !w.Contains("off")) return true;
        }
        if (Number && Keeps.Contains(first) && w.Count <= 3) return true;
        if ((Chat || Quiet) && !Strong)
        {
            if (button && Priced && Chat && Boosts.Contains(first) && w.Count <= 2) return true;
            if (button && first == "upgrade" && w.Count <= 3 && (media || Priced)) return true;
            return InChat.Contains(first) && w.Count <= (Chat ? 1 : 3) && !text;
        }
        if (Tube && first == "subscribe" && w.Count == 1 && !Plan) return false;
        if (Verbs.Contains(first) && (button || all[0] == first && all.Count <= 3 || first is "pay" or "checkout" or "place" && all.Count <= 5 || cost)) return true;
        if (button && w.Count <= 5 && VerbsAndNouns.Overlaps(w)) return true;
        if (first == "get" && w.Count == 1 && Priced && !Store) return true;
        if (Priced && first is "schedule" or "request" && Rides.Overlaps(w)) return true;
        if (Strong || Cart)
        {
            if (Goes.Contains(first) || w.Count <= 3 && Goes.Overlaps(w) || plain is "use this card" or "let s go" or "start") return true;
            if (Strong && !Soft && w.Count <= 3 && Last.Overlaps(w)) return true;
            return (Till || Card) && (plain == "accept" || plain.StartsWith("accept and", StringComparison.Ordinal));
        }
        if (Bank && !Lookup && Goes.Contains(first) && w.Count <= 3) return true;
        // Just an amount somewhere on the page: only what plainly goes on with it.
        if (!Priced || Lookup || w.Count > 4 || role == "link") return false;
        if (Sends.Contains(first) && Alone && w.Count <= 2) return true;
        if (first == "request" && button && w.Count <= 2 && !Asks.Overlaps(w)) return true;
        if (Mild.Contains(first)) return Monthly && w.Count == 1 && first != "send" || first == "join" && w.Contains("premium");
        return Goes.Contains(first) && w.Count <= 3 || first == "confirm" && button || plain == "let s go";
    }
}

/// <summary>A yes to one purchase: this much, to this one. It covers every step up to paying, and nothing that costs something else.</summary>
internal sealed partial class AgentPurchase
{
    readonly HashSet<string> _to;
    int _steps = 8, _ends = 2;
    string _last = "";

    public IReadOnlyList<AgentSum> Sums { get; }

    public AgentPurchase(string question)
    {
        var q = Regex.Replace(question, "[“”\"«»]", " ");
        Sums = AgentSum.All(q, loose: true);
        _to = To().Match(q) is { Success: true } m ? AgentGuard.Split(m.Value).Skip(1).Take(4).ToHashSet() : [];
    }

    [GeneratedRegex(@"\b(?:to|at|from|لـ|الى|إلى)\s+([^,.;:]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex To();

    static readonly HashSet<string> OnTheWay = AgentGuard.Set("checkout proceed continue next review متابعه استمر تالي"), Final = AgentGuard.Set("pay buy place ادفع");

    /// <summary>A step on the way there, not the payment itself.</summary>
    static bool Way(string label) => AgentGuard.Split(label) is var w && OnTheWay.Overlaps(w) && !Final.Overlaps(w);

    /// <summary>Is what stands there still what was agreed to? What isn't clear doesn't fit: then it is asked again, with the amount.</summary>
    public bool Fits(string tree, string label)
    {
        var p = AgentPiece.All(tree);
        var page = AgentPage.Sums(p, loose: true);
        bool Same(AgentSum a) => Sums.Any(s => s.Same(a));
        var own = AgentSum.All(label);
        if (Sums.Count == 0) return own.Count == 0 && page.Count == 0; // a yes without an amount opens nothing that costs a known one
        if (!own.All(Same)) return false;
        if (_to.Count > 0 && AgentPage.Payees(p).Any(x => !_to.Overlaps(AgentGuard.Split(x)))) return false;
        if (page.Count == 0) return true;
        if (AgentPage.Due(p, page, sub: false) is { Count: > 0 } due) return due.All(Same);
        if (!page.Any(s => Same(s.Sum))) return false;
        return own.Count > 0 || Way(label) || page.All(s => Same(s.Sum)); // several amounts and nobody says which one is meant
    }

    /// <summary>One more step of it. False: the yes is used up, and nothing is counted.</summary>
    public bool Take(string label)
    {
        if (_steps <= 0) return false;
        if (!Way(label))
        {
            // "Place order", then "Confirm"; never the same twice, and not a second one nobody can name (Windows).
            var said = string.Join(" ", AgentGuard.Split(label));
            if (!(_ends > 1 || _ends == 1 && said.Length > 0 && _last != said)) return false;
            (_ends, _last) = (_ends - 1, said);
        }
        _steps--;
        return true;
    }
}
