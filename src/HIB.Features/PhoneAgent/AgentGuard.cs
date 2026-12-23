// What the assistant's questions and presses are about: sending, deleting, calling, paying. Same words as the Mac's LiveGuard.
// It decides what "Always" allows from then on, and holds back a press that pays when nobody said yes to paying.
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HIB.Features.PhoneAgent;

[Flags]
public enum AgentKind { None = 0, Send = 1, Delete = 2, Call = 4, Pay = 8 }

internal static class AgentGuard
{
    static HashSet<string> Set(string words) => words.Split(' ', StringSplitOptions.RemoveEmptyEntries).SelectMany(Split).ToHashSet();

    static readonly (AgentKind Kind, HashSet<string> Words)[] Words =
    [
        (AgentKind.Pay, Set("pay payment buy purchase checkout order subscribe subscription transfer donate book booking reserve reservation trial bid topup withdraw donation ادفع دفع شراء شرا اشتر اشتري اطلب طلب تحويل حول اشتراك اشترك احجز حجز "
                            + "ode odeme satin payer acheter commander pagar comprar bezahlen kaufen paga acquista")),
        (AgentKind.Delete, Set("delete erase remove unsend trash bin discard clear leave uninstall reset block unfollow unfriend حذف احذف مسح امسح ازاله ازل افراغ تجاهل مغادره حظر sil supprimer effacer eliminar borrar loschen excluir elimina हटाएं حذفکریں")),
        (AgentKind.Call, Set("call dial facetime voicecall videochat اتصال اتصل مكالمه appeler llamar anrufen")),
        (AgentKind.Send, Set("send post publish tweet submit ارسال ارسل نشر انشر ابعت gonder yolla envoyer publier enviar publicar senden absenden invia بھیجیں भेजें")),
    ];
    static readonly HashSet<string> Never = Set("cancel don dont not never undo missed الغاء لا ارجاع");
    static readonly HashSet<string> Harmless =
    [
        "order history", "orders", "order details", "order status", "track order", "sort order", "order by date", "order by name", "reading order", "payment history", "payment methods", "payment details", "booking details",
        "transfer history", "file transfer", "transfer files", "google pay", "samsung pay", "apple pay",
    ];
    /// <summary>On a page where money is spent these are the last step.</summary>
    static readonly HashSet<string> Finals = Set("confirm continue accept agree ok proceed complete finish next place done yes approve authorize تاكيد متابعه موافق موافقه اتمام تم نعم");
    static readonly HashSet<string> Shops = Set("checkout payment pay bank wallet paypal cart basket amazon noon talabat careem booking tickets billing store الدفع بنك");
    /// <summary>There a press on something without a name counts too.</summary>
    static readonly HashSet<string> Tills = Set("checkout payment pay bank wallet paypal billing الدفع بنك");
    static readonly string[] Banks = ["bank", "nbd", "adcb", "mashreq", "adib", "hsbc", "paypal", "revolut", "binance", "coinbase", "wallet", "checkout"];
    static readonly HashSet<string> Money = Set("aed usd eur gbp sar dollars dirhams month year mo now with and for to the a from");
    static readonly HashSet<string> MoneyTalk = Set("dollars dollar aed dirhams dirham usd money price euros riyals دولار درهم ريال مبلغ");
    static readonly HashSet<string> Messages = Set("tell message text email reply forward share write comment answer رد رساله اخبر قل");
    static readonly HashSet<string> Telling = Set("tell message text email reply answer ask اخبر قل");
    static readonly HashSet<string> Sending = Set("send write post ارسل");
    static readonly HashSet<string> About = Set("about that saying asking whether if regarding بخصوص عن ان انه بان");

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
        var plain = Regex.Replace(sb.ToString(), " +", " ").Replace("check out", "checkout").Replace("top up", "topup").Replace("video chat", "videochat");
        return plain.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w =>
        {
            foreach (var p in new[] { "وال", "بال", "لل", "ال" }) if (w.StartsWith(p, StringComparison.Ordinal) && w.Length > p.Length + 2) return w[p.Length..];
            return w;
        }).ToList();
    }

    /// <summary>
    /// What a question is about. What's in quotes, and what a message is about, is what would be written, not done; with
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
        return k;
    }

    /// <summary>Does pressing this pay, by its own words? A whole sentence isn't a button.</summary>
    internal static bool PaysBy(string label, bool shop)
    {
        var all = Split(label);
        if (Harmless.Contains(string.Join(" ", all))) return false;
        var w = all.Where(x => !Money.Contains(x) && !double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out _)).ToList();
        if (w.Count == 0 || Never.Overlaps(w.Take(5))) return false;
        var pay = Words[0].Words;
        if (w.Count > 5) return all.Count <= 16 && !".?!؟".Contains(label.TrimEnd()[^1]) && pay.Contains(w[0]);
        return pay.Overlaps(w) || shop && w.Count <= 3 && Finals.Overlaps(w);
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

    /// <summary>Would this step pay for something, or may it, on a page where one pays?</summary>
    public static bool Pays(string tool, JsonObject input, string tree, string front)
    {
        var f = front.ToLowerInvariant();
        var at = Split(f);
        bool bank = Banks.Any(b => f.Contains(b, StringComparison.Ordinal)), shop = bank || Shops.Overlaps(at), till = bank || Tills.Overlaps(at);
        switch (tool)
        {
            case "click" or "double_click" or "tap" or "long_press":
                return Label(tree, Json.Number(input["x"]), Json.Number(input["y"])) is { } l ? PaysBy(l, shop) : till;
            case "swipe": // "slide to pay"
                return Label(tree, Json.Number(input["x1"]), Json.Number(input["y1"])) is { } s && Split(s).Any(w => w is "slide" or "swipe" or "اسحب" or "مرر") && PaysBy(s, shop);
            case "press_keys" or "key":
                return till && Split(Json.Str(input["keys"]) ?? Json.Str(input["name"]) ?? "").Any(k => k is "enter" or "return" or "space");
            case "type_text":
                return till && (Json.Str(input["text"]) ?? "").AsSpan().IndexOfAny('\n', '\r') >= 0; // a line break presses Enter
            default: return false;
        }
    }

    public const string Held = "Held back: this may pay for something, and the user hasn't said yes to paying. Call request_confirmation first and say what is paid for, to whom and how much. After a yes, do exactly this step.";
}
