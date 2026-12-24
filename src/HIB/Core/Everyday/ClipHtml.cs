// H.I.B (docs/SPACE.md §26): Windows keeps formatted text as "HTML Format": a head that says at which byte the page and the copied part of
// it begin and end, then the page in UTF-8. Everywhere else it is only the html.
using System;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace HIB.Core.Phone;

public static partial class ClipHtml
{
    [GeneratedRegex(@"StartFragment:(\d{1,10})\s+EndFragment:(\d{1,10})")] private static partial Regex Fragment();

    /// <summary>The copied part; null when it isn't one, or too much.</summary>
    public static string? Read(byte[]? data)
    {
        if (data is not { Length: > 20 } || data.Length > Clip.MaxHtml * 4) return null;
        var m = Fragment().Match(Encoding.ASCII.GetString(data, 0, Math.Min(400, data.Length)));
        if (!m.Success || !int.TryParse(m.Groups[1].Value, out var from) || !int.TryParse(m.Groups[2].Value, out var to) || from <= 0 || to <= from || to > data.Length) return null;
        return to - from > Clip.MaxHtml ? null : Encoding.UTF8.GetString(data, from, to - from).Trim('\0');
    }

    public static byte[] Write(string html)
    {
        const string open = "<html><body>\r\n<!--StartFragment-->", close = "<!--EndFragment-->\r\n</body></html>";
        static string Head(int a, int b, int c, int d) => string.Create(CultureInfo.InvariantCulture, $"Version:0.9\r\nStartHTML:{a:D10}\r\nEndHTML:{b:D10}\r\nStartFragment:{c:D10}\r\nEndFragment:{d:D10}\r\n");
        int head = Head(0, 0, 0, 0).Length, from = head + open.Length, to = from + Encoding.UTF8.GetByteCount(html);
        return Encoding.UTF8.GetBytes(Head(head, to + close.Length, from, to) + open + html + close + "\0");
    }
}
