using System.Text;

namespace NetKitty.Logic.Terminal;

/// One character set a host's terminal can use.
/// <param name="Id">What is stored in `HostRecord.Charset`.</param>
/// <param name="Iana">The IANA name, for display and loose matching.</param>
/// <param name="CodePage">The Windows code page .NET knows it by.</param>
public sealed record TerminalCharsetOption(string Id, string Title, string Iana, int CodePage);

/// The character sets a host's terminal can use, as `TerminalCharset` on the Mac. The core
/// only stores the name; the terminal decodes what the server sends and encodes what is
/// typed. xterm.js reads UTF-8, so a host on another charset has its output turned into
/// UTF-8 before it is drawn, and typed UTF-8 turned back into the host's charset before it
/// is sent.
///
/// Only charsets with one byte per character are offered: they decode a byte at a time, so
/// output split anywhere decodes the same, and every one of them leaves ASCII alone, so
/// escape sequences pass through untouched.
public static class TerminalCharset
{
    public const string Utf8 = "UTF-8";

    static TerminalCharset()
    {
        // KOI8, CP866, the windows-125x pages and Mac Roman come from here; it ships with .NET.
        System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static IReadOnlyList<TerminalCharsetOption> Options { get; } =
    [
        new("UTF-8", "UTF-8", "UTF-8", 65001),
        new("ISO-8859-1", "Western (ISO-8859-1)", "ISO-8859-1", 28591),
        new("ISO-8859-15", "Western (ISO-8859-15)", "ISO-8859-15", 28605),
        new("Windows-1252", "Western (Windows-1252)", "windows-1252", 1252),
        new("ISO-8859-2", "Central European (ISO-8859-2)", "ISO-8859-2", 28592),
        new("Windows-1250", "Central European (Windows-1250)", "windows-1250", 1250),
        new("KOI8-R", "Cyrillic (KOI8-R)", "KOI8-R", 20866),
        new("KOI8-U", "Ukrainian (KOI8-U)", "KOI8-U", 21866),
        new("Windows-1251", "Cyrillic (Windows-1251)", "windows-1251", 1251),
        new("ISO-8859-5", "Cyrillic (ISO-8859-5)", "ISO-8859-5", 28595),
        new("CP866", "Cyrillic DOS (CP866)", "IBM866", 866),
        new("ISO-8859-7", "Greek (ISO-8859-7)", "ISO-8859-7", 28597),
        new("ISO-8859-9", "Turkish (ISO-8859-9)", "ISO-8859-9", 28599),
        new("Mac-Roman", "Mac Roman", "macintosh", 10000),
    ];

    static readonly Dictionary<string, string> Aliases = new()
    {
        ["utf8"] = "UTF-8", ["latin1"] = "ISO-8859-1", ["latin9"] = "ISO-8859-15", ["cp1251"] = "Windows-1251",
        ["win1251"] = "Windows-1251", ["cp1252"] = "Windows-1252", ["cp1250"] = "Windows-1250",
        ["ibm866"] = "CP866", ["866"] = "CP866", ["macroman"] = "Mac-Roman", ["macintosh"] = "Mac-Roman",
    };

    /// The option a stored name means, matched loosely: `koi8r`, `cp1251` and `latin1` are
    /// what people and other apps write. Null for a name not offered here; a null name is
    /// UTF-8.
    public static TerminalCharsetOption? Option(string? stored)
    {
        if (stored is null) return Options[0];
        var key = Normalized(stored);
        if (Aliases.TryGetValue(key, out var alias)) return Options.FirstOrDefault(o => o.Id == alias);
        return Options.FirstOrDefault(o => Normalized(o.Id) == key || Normalized(o.Iana) == key);
    }

    /// What to store for a choice: nothing for UTF-8, the default.
    public static string? Stored(string id) => id == Utf8 ? null : id;

    /// The title for a stored value, including one this version does not know.
    public static string Title(string? stored) =>
        Option(stored)?.Title ?? $"{stored ?? Utf8} (not known here, UTF-8 is used)";

    static string Normalized(string name) =>
        new(name.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// The .NET encoding for an option, failing loudly on bytes or characters it lacks, so
    /// the codec can tell them apart. Null if this runtime does not have it.
    public static Encoding? Encoding(TerminalCharsetOption option)
    {
        try
        {
            return System.Text.Encoding.GetEncoding(
                option.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException) { return null; }
    }
}

/// Turns a host's output into UTF-8 for the terminal, and typed UTF-8 into the host's
/// charset, as `TerminalTextCodec` on the Mac. `Create` returns null when there is nothing
/// to do: UTF-8, or a name not known here.
///
/// `Decode` keeps no state and may be called from any thread. `Encode` remembers half a
/// typed character between calls, so one codec serves one session's input, from one thread.
public sealed class TerminalTextCodec
{
    /// Sent for a typed character the charset has no byte for.
    public const byte Replacement = 0x3F;

    static readonly byte[] ReplacementCharacter = [0xEF, 0xBF, 0xBD];

    public string CharsetId { get; }
    /// Each byte's character, as UTF-8.
    readonly byte[][] decodeTable;
    readonly Dictionary<int, byte> encodeTable;
    /// The start of a UTF-8 character that the last `Encode` call ended in the middle of.
    byte[] pending = [];

    TerminalTextCodec(string charsetId, byte[][] decodeTable, Dictionary<int, byte> encodeTable)
    {
        CharsetId = charsetId;
        this.decodeTable = decodeTable;
        this.encodeTable = encodeTable;
    }

    public static TerminalTextCodec? Create(string? charset)
    {
        if (TerminalCharset.Option(charset) is not { } option || option.Id == TerminalCharset.Utf8) return null;
        if (TerminalCharset.Encoding(option) is not { } encoding) return null;
        var decode = new byte[256][];
        var encode = new Dictionary<int, byte>();
        for (var b = 0; b < 256; b++)
        {
            string text;
            try { text = encoding.GetString([(byte)b]); }
            catch (DecoderFallbackException) { text = ""; }
            var runes = text.EnumerateRunes().ToList();
            if (runes.Count != 1)
            {
                // A byte with no character in this charset.
                decode[b] = ReplacementCharacter;
                continue;
            }
            var scalar = runes[0].Value;
            // Every charset offered leaves ASCII as it is; one that did not would break
            // escape sequences, so it is refused rather than half used.
            if (b < 0x80 && scalar != b) return null;
            decode[b] = Encoding.UTF8.GetBytes(text);
            encode.TryAdd(scalar, (byte)b);
        }
        return new TerminalTextCodec(option.Id, decode, encode);
    }

    /// The host's bytes as UTF-8. Each byte is a character, so a chunk may end anywhere.
    public byte[] Decode(ReadOnlySpan<byte> bytes)
    {
        if (IsAscii(bytes)) return bytes.ToArray();
        var output = new List<byte>(bytes.Length * 2);
        foreach (var b in bytes)
        {
            if (b < 0x80) output.Add(b);
            else output.AddRange(decodeTable[b]);
        }
        return output.ToArray();
    }

    /// Typed UTF-8 in the host's charset. A character split across two calls is finished in
    /// the second; one the charset can't write is sent as `?`.
    public byte[] Encode(ReadOnlySpan<byte> bytes)
    {
        if (pending.Length == 0 && IsAscii(bytes)) return bytes.ToArray();
        var input = new byte[pending.Length + bytes.Length];
        pending.CopyTo(input, 0);
        bytes.CopyTo(input.AsSpan(pending.Length));
        pending = [];
        var output = new List<byte>(input.Length);
        var index = 0;
        while (index < input.Length)
        {
            var lead = input[index];
            if (lead < 0x80)
            {
                output.Add(lead);
                index++;
                continue;
            }
            int length;
            switch (lead)
            {
                case >= 0xC2 and <= 0xDF: length = 2; break;
                case >= 0xE0 and <= 0xEF: length = 3; break;
                case >= 0xF0 and <= 0xF4: length = 4; break;
                default:
                    // A stray continuation byte or an invalid lead.
                    output.Add(Replacement);
                    index++;
                    continue;
            }
            var available = input.Length - index;
            var continuation = input.AsSpan(index + 1, Math.Min(input.Length, index + length) - index - 1);
            var valid = true;
            foreach (var c in continuation) valid &= (c & 0xC0) == 0x80;
            if (!valid)
            {
                output.Add(Replacement);
                index++;
                continue;
            }
            if (available < length)
            {
                pending = input[index..];
                break;
            }
            var scalar = lead & (0xFF >> (length + 1));
            foreach (var c in continuation) scalar = (scalar << 6) | (c & 0x3F);
            output.Add(encodeTable.TryGetValue(scalar, out var mapped) ? mapped : Replacement);
            index += length;
        }
        return output.ToArray();
    }

    static bool IsAscii(ReadOnlySpan<byte> bytes) => System.Text.Ascii.IsValid(bytes);
}
