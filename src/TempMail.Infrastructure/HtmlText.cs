using System.Net;
using System.Text.RegularExpressions;

namespace TempMail.Infrastructure;

/// <summary>Builds the plain-text alternative of an HTML email body.</summary>
public static partial class HtmlText
{
    public static string ToPlainText(string html)
    {
        var s = Invisible().Replace(html ?? "", "");
        s = LineBreak().Replace(s, "\n");
        s = BlockEnd().Replace(s, "\n\n");
        s = ListItem().Replace(s, "\n• ");
        s = Tag().Replace(s, "");
        s = WebUtility.HtmlDecode(s).Replace(' ', ' ');
        s = Spaces().Replace(s, " ");
        s = SpaceAroundNewline().Replace(s, "\n");
        s = BlankLines().Replace(s, "\n\n");
        return s.Trim();
    }

    [GeneratedRegex(@"<(head|style|script|title)\b[^>]*>.*?</\1\s*>|<!--.*?-->", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Invisible();
    [GeneratedRegex(@"<br\s*/?>|</tr\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreak();
    [GeneratedRegex(@"</(p|div|h[1-6]|table|ul|ol|blockquote|section|header|footer)\s*>|<hr\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockEnd();
    [GeneratedRegex(@"<li\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ListItem();
    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tag();
    [GeneratedRegex(@"[ \t\r\f\v]+")]
    private static partial Regex Spaces();
    [GeneratedRegex(@" *\n *")]
    private static partial Regex SpaceAroundNewline();
    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();
}
