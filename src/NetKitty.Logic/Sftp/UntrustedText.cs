using System.Globalization;
using System.Text;

namespace NetKitty.Logic.Sftp;

/// Text that came from a server, as `UntrustedText` on the Mac. It is shown as plain text
/// only, and these strip what could make it pretend to be something else: control
/// characters, escape sequences and bidirectional overrides that reorder what the user reads.
public static class UntrustedText
{
    /// True for a character that changes how text reads without showing up itself. The
    /// zero-width joiners stay: Persian words and emoji need them, and they reorder nothing.
    public static bool IsHidden(Rune rune)
    {
        if (rune.Value is 0x200C or 0x200D) return false;
        return Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
    }

    /// For a name the user has to judge, such as a remote file name. Stripping would make a
    /// spoofed name look clean, so every hidden character shows as `⟦U+202E⟧`.
    public static string Visible(string text, int limit = 512)
    {
        var result = new StringBuilder(text.Length);
        var count = 0;
        foreach (var rune in Runes(text))
        {
            if (count++ >= limit) break;
            if (IsHidden(rune)) result.Append("⟦U+").Append(rune.Value.ToString("X4")).Append('⟧');
            else result.Append(rune.ToString());
        }
        return result.ToString();
    }

    /// Drops hidden characters but keeps line breaks and tabs.
    public static string Cleaned(string text, int limit = 4000)
    {
        var result = new StringBuilder(text.Length);
        var count = 0;
        foreach (var rune in Runes(text))
        {
            if (count++ >= limit) break;
            if (rune.Value is '\n' or '\t' || !IsHidden(rune)) result.Append(rune.ToString());
        }
        return result.ToString();
    }

    public static string SingleLine(string text, int limit) =>
        Cleaned(text, limit).Replace('\n', ' ').Replace('\t', ' ').Trim(' ');

    public static bool ContainsHidden(string text)
    {
        foreach (var rune in Runes(text)) if (IsHidden(rune)) return true;
        return false;
    }

    /// The text's scalars. A lone surrogate, which a server can send, comes out as U+FFFD
    /// rather than throwing.
    static IEnumerable<Rune> Runes(string text)
    {
        for (var i = 0; i < text.Length;)
        {
            if (Rune.DecodeFromUtf16(text.AsSpan(i), out var rune, out var used) == System.Buffers.OperationStatus.Done)
            {
                yield return rune;
                i += used;
            }
            else
            {
                yield return new Rune(0xFFFD);
                i += 1;
            }
        }
    }
}
