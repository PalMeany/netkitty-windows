using System.Globalization;
using System.Text;

namespace NetKitty.Logic.Terminal;

/// Text that came from a server, as `UntrustedText` on the Mac. It is shown as plain text
/// only, and these strip what could make it pretend to be something else: control
/// characters, escape sequences and bidirectional overrides that reorder what the user reads.
public static class UntrustedText
{
    static readonly HashSet<int> BidiControls =
    [
        0x202A, 0x202B, 0x202C, 0x202D, 0x202E, 0x2066, 0x2067, 0x2068, 0x2069, 0x2028, 0x2029,
    ];

    /// True for a character that changes how text reads without showing up itself. The
    /// zero-width joiners stay: Persian words and emoji sequences need them.
    public static bool IsHidden(int scalar)
    {
        if (scalar is 0x200C or 0x200D) return false;
        if (BidiControls.Contains(scalar)) return true;
        if (scalar < 0x20 || (scalar >= 0x7F && scalar <= 0x9F)) return true;
        var category = CharUnicodeInfo.GetUnicodeCategory(scalar);
        return category is UnicodeCategory.Control or UnicodeCategory.Format;
    }

    /// For a name the user has to judge: every hidden character shows as `⟦U+202E⟧`.
    public static string Visible(string text, int limit = 512)
    {
        var result = new StringBuilder();
        foreach (var rune in Scalars(text, limit))
        {
            if (IsHidden(rune.Value)) result.Append($"⟦U+{rune.Value:X4}⟧");
            else result.Append(rune.ToString());
        }
        return result.ToString();
    }

    public static string Cleaned(string text, int limit = 4000)
    {
        var result = new StringBuilder();
        foreach (var rune in Scalars(text, limit))
        {
            if (rune.Value == '\n' || rune.Value == '\t' || !IsHidden(rune.Value)) result.Append(rune.ToString());
        }
        return result.ToString();
    }

    public static string SingleLine(string text, int limit) =>
        Cleaned(text, limit).Replace('\n', ' ').Replace('\t', ' ').Trim(' ');

    static IEnumerable<Rune> Scalars(string text, int limit)
    {
        var count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (count++ >= limit) yield break;
            yield return rune;
        }
    }
}
