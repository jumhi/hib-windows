// Is this press paying? Judged by the page, not by a list of shops: is there an amount, a sum, a card field, and is this a button that goes on?
// Paying is the one thing the assistant always asks for, so nothing may slip through; and every needless question teaches people to press Yes
// without reading, so an ordinary hour of shopping, chatting and mail stays quiet. The Mac's LiveMoney (Core/Live/LiveMoney.swift), rule by rule;
// both run the same list of cases (guard-cases.json).
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace HIB.Features.PhoneAgent;

/// <summary>The page or app in front, as far as money goes.</summary>
internal sealed class AgentPage
{
    static HashSet<string> Set(string words) => AgentGuard.Set(words);
    const RegexOptions Plain = RegexOptions.CultureInvariant;

    public string App { get; }
    public bool Browser { get; }
    public bool Chat { get; }
    public bool Quiet { get; }
    public bool Lookup { get; }
    public bool Store { get; }
    public bool Tube { get; }
    /// <summary>An amount stands somewhere.</summary>
    public bool Priced { get; }
    /// <summary>A card, account or payee is asked for.</summary>
    public bool Card { get; }
    /// <summary>There is a sum to pay.</summary>
    public bool Sum { get; }
    /// <summary>A checkout or a bank by its name.</summary>
    public bool Till { get; }
    public bool Cart { get; }
    /// <summary>Here everything that goes on is the last step.</summary>
    public bool Strong => Till || Card || Sum && !Cart;

    const string Currency = @"aed|usd|eur|gbp|sar|egp|qar|kwd|bhd|omr|inr|pkr|try|dhs?|dollars?|dirhams?|euros?|riyals?|pounds?|rupees?|درهم|دراهم|دولار|ريال|جنيه|د\.إ|د\.ا|ر\.س";
    const string Number = @"([0-9][0-9,]*(?:\.[0-9]+)?)";
    static readonly Regex Money = new($@"(?:[$€£₹₺]|(?<![\p{{L}}])(?:{Currency}))\.?\s?{Number}|{Number}\s?(?:[$€£₹₺]|(?:{Currency})(?![\p{{L}}]))", Plain);

    /// <summary>Arabic and Persian digits as ours.</summary>
    internal static string Digits(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s) sb.Append(c switch { >= '\u0660' and <= '\u0669' => (char)(c - 0x660 + '0'), >= '\u06F0' and <= '\u06F9' => (char)(c - 0x6F0 + '0'), '\u066B' => '.', '\u066C' => ',', _ => c });
        return sb.ToString();
    }

    /// <summary>"$500", "AED 1,000.00", "40 dirhams", "٢٤٠ د.إ" as numbers.</summary>
    internal static List<double> Amounts(string s)
        => Money.Matches(Digits(s).ToLowerInvariant()).Select(m => (m.Groups[1].Success ? m.Groups[1] : m.Groups[2]).Value.Replace(",", ""))
            .Select(n => double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN).Where(d => !double.IsNaN(d)).ToList();

    static readonly string[] Papers = ["google docs", "google sheets", "google slides", "google calendar", "notion"];
    static readonly string[] Tools = ["finder", "explorer", "excel", "numbers", "preview", "word", "pages", "keynote", "powerpoint", "notes", "calendar", "reminders", "music", "spotify", "photos", "textedit", "notepad", "settings", "preferences", "code", "xcode", "cursor", "maps", "acrobat", "books", "podcasts",
                                      "onenote", "calculator", "paint", "wordpad", "media player", "to do", "snipping tool"];
    static readonly string[] Searches = ["google search", "bing", "duckduckgo", "wikipedia", "youtube"];
    static readonly string[] Stores = ["app store", "microsoft store", "com.android.vending", "play store"];
    static readonly string[] BankApps = ["bank", "nbd", "adcb", "mashreq", "adib", "hsbc", "paypal", "revolut", "binance", "coinbase", "wallet"];
    static readonly HashSet<string> Carts = Set("cart basket bag سله عربه"), Checkouts = Set("checkout payment billing paypal revolut binance coinbase دفع سداد"),
        Completing = Set("اتمام اكمال"), Buying = Set("شراء طلب"), Banks = Set("bank banking wallet invoice pay بنك محفظه");
    static readonly Regex Payee = new(@"""(to|pay to|recipient|transfer to|you send|you pay|sending to|إلى|الى) ?[^""]*""", Plain);
    static readonly Regex Total = new(@"(?<![\p{L}])(total|مجموع|المجموع|اجمالي|الاجمالي|إجمالي|الإجمالي)(?![\p{L}])", Plain);

    /// <param name="front">"app, title" of the window in front.</param>
    /// <param name="tree">What is on it, one line per element.</param>
    public AgentPage(string front, string tree)
    {
        front = front.ToLowerInvariant();
        App = AgentGuard.AppOf(front);
        var titles = AgentGuard.Titles(front);
        var words = AgentGuard.Split(front).ToHashSet();
        Browser = AgentGuard.IsWeb(front);
        Chat = AgentGuard.Chatting(front);
        bool Ends(string name) => titles.Any(t => t.EndsWith(name, StringComparison.Ordinal));
        Quiet = Browser ? Papers.Any(Ends) : Tools.Any(t => App == t || App.EndsWith(" " + t, StringComparison.Ordinal));
        Lookup = Browser && Searches.Any(s => Ends(s) || Ends(s + " - search"));
        Tube = front.Contains("youtube", StringComparison.Ordinal);
        Store = Stores.Any(s => front.Contains(s, StringComparison.Ordinal));
        var body = Digits(tree).ToLowerInvariant();
        bool Has(params string[] any) => any.Any(a => body.Contains(a, StringComparison.Ordinal));
        Priced = Amounts(body).Count > 0;
        var number = Has("card number", "cvv", "cvc", "security code", "رقم البطاقة", "رقم بطاقه");
        var to = Has("beneficiary", "iban", "المستفيد", "ايبان", "آيبان", "الآيبان") || Payee.IsMatch(body);
        var order = Has("order total", "order summary", "subtotal", "total to pay", "amount due", "place order", "due today", "المجموع الفرعي", "ملخص الطلب");
        Cart = words.Overlaps(Carts);
        if (Quiet) return;
        if (Chat) { (Card, Sum) = (number, Priced && order); return; }
        Card = number || to && Priced;
        Sum = !Lookup && Priced && (order || Total.IsMatch(body));
        Till = !Lookup && (words.Overlaps(Checkouts) || words.Overlaps(Completing) && words.Overlaps(Buying) || Priced && words.Overlaps(Banks) || !Browser && BankApps.Any(b => App.Contains(b, StringComparison.Ordinal)));
    }

    // ---------------- a button ----------------

    /// <summary>What asks for money by itself, said as something to do.</summary>
    static readonly HashSet<string> Verbs = Set("pay buy purchase subscribe transfer donate book reserve order renew upgrade recharge topup withdraw bid checkout "
        + "ادفع دفع اشتر اشتري شراء اطلب حول تحويل اشترك احجز جدد تجديد سدد سداد ترقيه ode satin payer acheter commander pagar comprar bezahlen kaufen paga acquista भुगतान खरीदें");
    static readonly HashSet<string> VerbsAndNouns = [.. Verbs, .. Set("payment subscription donation booking reservation trial renewal طلب اشتراك حجز odeme")];
    /// <summary>These go on with it.</summary>
    static readonly HashSet<string> Goes = Set("confirm send proceed place approve authorize request join sell continue extend boost activate yalla swipe slide تاكيد متابعه استمر استمرار اتمام اكمل اكمال ارسال ارسل يلا موافقه");
    /// <summary>These only where it is clear that this is the end of a purchase.</summary>
    static readonly HashSet<string> Last = Set("submit complete finish next ok done yes agree موافق تم نعم التالي تالي");
    static readonly HashSet<string> Free = ["continue shopping", "continue browsing", "continue reading", "keep shopping", "buy again", "get started", "get directions", "start", "start here", "book club", "request a quote", "request info", "request a demo", "request a callback", "send feedback", "send message", "send a message", "join meeting", "join call", "join a meeting"];
    /// <summary>Lists, fields and pictures lead somewhere or take words; what they say isn't what they do. In the words of the Mac, the phone and Windows.</summary>
    static readonly HashSet<string> Passive = ["row", "cell", "outline", "textarea", "textfield", "searchfield", "edittext", "image", "imageview", "dockitem", "disclosuretriangle", "listitem", "treeitem", "dataitem", "edit", "document", "item", "field"];
    static readonly HashSet<string> Units = [.. AgentGuard.Money, .. Set("dh dhs درهم ريال دولار د ا ر س per")];
    static readonly HashSet<string> Gifts = Set("gift stars coins هديه"), Sends = Set("send ارسل ارسال"), Extras = Set("pro premium plus funds money credits credit balance"),
        InChat = Set("pay buy purchase donate subscribe renew topup recharge ادفع اشتري اشترك"), Starts = Set("start ابدا"), Members = Set("membership plan premium subscription عضويه");

    /// <summary>Does a press on this pay, or go on with paying, here?</summary>
    public bool Pays(string label, string role, HashSet<string> harmless, HashSet<string> never)
    {
        role = role.ToLowerInvariant();
        var all = AgentGuard.Split(Digits(label));
        var plain = string.Join(" ", all);
        var cost = Amounts(label).Count > 0;
        if (Passive.Contains(role) || Free.Contains(plain) || all.Count > 16 || label.Contains('?') || label.Contains('؟')) return false;
        if (plain is "apple pay" or "google pay" or "samsung pay") return Strong || Priced && !Chat && !Quiet;
        if (harmless.Contains(plain)) return false;
        var w = all.Where(x => !Units.Contains(x) && !double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out _)).ToList();
        var text = role is "text" or "statictext"; // read off the picture: it may be a button, or just words
        if (w.Count == 0) return cost && (Store || !text && role != "link" && !Chat && !Quiet); // a button that is a price
        var first = w[0];
        if (never.Overlaps(w.Take(5))) return false;
        if (cost && (first is "tip" or "gift" || Verbs.Contains(first) || Goes.Contains(first)) && (w.Count <= 5 || Verbs.Contains(first))) return true;
        if (Sends.Contains(first) && Gifts.Overlaps(w)) return true;
        if (first is "get" or "add" or "upgrade" && !text && w.Count <= 4 && Extras.Overlaps(w)) return true;
        if ((Chat || Quiet) && !Strong) return InChat.Contains(first) && w.Count <= (Chat ? 1 : 3) && !text;
        if (Tube && first == "subscribe" && !Priced) return false;
        var button = role != "link" && !text;
        if (Verbs.Contains(first) && (button || all[0] == first && all.Count <= 3 || first is "pay" or "checkout" or "place" && all.Count <= 5 || cost)) return true;
        if (button && w.Count <= 5 && VerbsAndNouns.Overlaps(w)) return true;
        if (first == "get" && w.Count == 1 && Priced && !Store) return true;
        if (Starts.Contains(first) && Members.Overlaps(w)) return true;
        if (Strong || Cart)
        {
            if (Goes.Contains(first) || w.Count <= 3 && Goes.Overlaps(w) || plain is "use this card" or "let s go" or "start") return true;
            if (Strong && w.Count <= 3 && Last.Overlaps(w)) return true;
            return (Till || Card) && (plain == "accept" || plain.StartsWith("accept and", StringComparison.Ordinal));
        }
        // Just an amount somewhere on the page: only what plainly goes on with it.
        if (!Priced || Lookup || w.Count > 3 || role == "link") return false;
        if (first is "continue" or "activate") return w.Count == 1;
        if (first == "join") return w.Count == 1 || w.Contains("premium");
        return Goes.Contains(first) || plain == "let s go";
    }
}

/// <summary>A yes to one purchase: this much, to this one. It covers every step up to paying, and nothing that costs something else.</summary>
internal sealed partial class AgentPurchase
{
    readonly HashSet<string> _to;
    int _steps = 8, _ends = 2;
    string _last = "";

    public IReadOnlyList<double> Sums { get; }

    public AgentPurchase(string question)
    {
        var q = Regex.Replace(question, "[“”\"«»]", " ");
        Sums = AgentPage.Amounts(q);
        _to = To().Match(q) is { Success: true } m ? AgentGuard.Split(m.Value).Skip(1).Take(4).ToHashSet() : [];
    }

    [GeneratedRegex(@"\b(?:to|at|from|لـ|الى|إلى)\s+([^,.;:]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex To();
    [GeneratedRegex(@"(?<![\p{L}])(order total|total to pay|total|amount due|due today|الإجمالي|الاجمالي|المجموع)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex SumLine();
    [GeneratedRegex("sub ?total", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Part();
    [GeneratedRegex(@"(-?[0-9]+),(-?[0-9]+)( \(off\))?$")] private static partial Regex Middle();
    [GeneratedRegex(@"bounds=\[-?[0-9]+,(-?[0-9]+),-?[0-9]+,(-?[0-9]+)\]")] private static partial Regex Bounds();
    [GeneratedRegex("\"(?:To|Pay to|Sending to|Recipient|Beneficiary):? ([^\"]+)\"")] private static partial Regex Payee();

    static double? Height(string line)
    {
        if (Middle().Match(line) is { Success: true } m) return double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        if (Bounds().Match(line) is { Success: true } b) return (double.Parse(b.Groups[1].Value, CultureInfo.InvariantCulture) + double.Parse(b.Groups[2].Value, CultureInfo.InvariantCulture)) / 2;
        return null;
    }

    /// <summary>Is what stands there still what was agreed to?</summary>
    public bool Fits(string tree, string label)
    {
        bool Same(List<double> a) => a.Any(x => Sums.Any(s => Math.Abs(s - x) < 0.01));
        if (AgentPage.Amounts(label) is { Count: > 0 } own && !Same(own)) return false;
        var lines = AgentPage.Digits(tree).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd()).ToList();
        if (lines.SelectMany(AgentPage.Amounts).ToList() is { Count: > 0 } page && !Same(page)) return false;
        // The sum itself, where the page names it: in the same line, or beside it.
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            if (!SumLine().IsMatch(l) || Part().IsMatch(l)) continue;
            var sum = AgentPage.Amounts(l);
            if (sum.Count == 0 && Height(l) is { } y) sum = lines.Where(o => o != l && Height(o) is { } z && Math.Abs(z - y) < 12).SelectMany(AgentPage.Amounts).ToList();
            if (sum.Count > 0 && !Same(sum)) return false;
        }
        if (_to.Count == 0) return true;
        return lines.All(l => Payee().Match(l) is not { Success: true } m || _to.Overlaps(AgentGuard.Split(m.Groups[1].Value)));
    }

    static readonly HashSet<string> Way = AgentGuard.Set("checkout proceed continue next review متابعه استمر تالي"), Final = AgentGuard.Set("pay buy place ادفع");

    /// <summary>One more step of it. False: the yes is used up, and nothing is counted.</summary>
    public bool Take(string label)
    {
        var w = AgentGuard.Split(label);
        if (_steps <= 0) return false;
        if (!Way.Overlaps(w) || Final.Overlaps(w))
        {
            // "Place order", then "Confirm"; never the same twice, and not a second one nobody can name.
            var said = string.Join(" ", w);
            if (!(_ends > 1 || _ends == 1 && said.Length > 0 && _last != said)) return false;
            (_ends, _last) = (_ends - 1, said);
        }
        _steps--;
        return true;
    }
}
