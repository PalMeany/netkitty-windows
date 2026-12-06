using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NetKitty.Logic.Vault;

/// Text that came from a server or a file. It is shown as plain text only, and these strip
/// what could make it pretend to be something else: control characters, escape sequences and
/// bidirectional overrides that reorder what the user reads. As `UntrustedText` on the Mac.
public static class UntrustedText
{
    static readonly HashSet<int> Bidi = [0x202A, 0x202B, 0x202C, 0x202D, 0x202E, 0x2066, 0x2067, 0x2068, 0x2069, 0x2028, 0x2029];

    /// True for a character that changes how text reads without showing up itself. The
    /// zero-width joiners stay: Persian words and emoji need them.
    public static bool IsHidden(Rune rune)
    {
        if (rune.Value is 0x200C or 0x200D) return false;
        if (Bidi.Contains(rune.Value)) return true;
        var category = Rune.GetUnicodeCategory(rune);
        return category is UnicodeCategory.Control or UnicodeCategory.Format;
    }

    public static string Cleaned(string text, int limit = 4000)
    {
        var builder = new StringBuilder();
        var count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (count++ >= limit) break;
            if (rune.Value is '\n' or '\t' || !IsHidden(rune)) builder.Append(rune.ToString());
        }
        return builder.ToString();
    }

    public static string SingleLine(string text, int limit) =>
        Cleaned(text, limit).Replace('\n', ' ').Replace('\t', ' ').Trim(' ');

    /// For a name the user has to judge: every hidden character shows as `⟦U+202E⟧`.
    public static string Visible(string text, int limit = 512)
    {
        var builder = new StringBuilder();
        var count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (count++ >= limit) break;
            if (IsHidden(rune)) builder.Append($"⟦U+{rune.Value:X4}⟧");
            else builder.Append(rune.ToString());
        }
        return builder.ToString();
    }
}

public static class Words
{
    /// "1 key", "3 keys", "2 entries".
    public static string Counted(int n, string one, string? many = null) =>
        $"{n} {(n == 1 ? one : many ?? one + "s")}";

    /// The words of a query, lower case, split on white space.
    public static string[] Terms(string query) =>
        query.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// Every word of the query is somewhere in the fields, ignoring case.
    public static bool MatchesAll(string query, params string?[] fields)
    {
        var terms = Terms(query);
        if (terms.Length == 0) return true;
        var haystack = string.Join(' ', fields.Select(f => f ?? "")).ToLowerInvariant();
        return terms.All(haystack.Contains);
    }

    public static string? Trimmed(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }
}

/// Compares names the way Finder does (`localizedStandardCompare`): case does not matter,
/// and runs of digits compare as numbers, so `web-2` comes before `web-10`.
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    public int Compare(string? a, string? b)
    {
        a ??= "";
        b ??= "";
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                var x = a[si..i].TrimStart('0');
                var y = b[sj..j].TrimStart('0');
                if (x.Length != y.Length) return x.Length.CompareTo(y.Length);
                var digits = string.CompareOrdinal(x, y);
                if (digits != 0) return digits;
                continue;
            }
            var c = string.Compare(a[i].ToString(), b[j].ToString(), CultureInfo.CurrentCulture,
                CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);
            if (c != 0) return c;
            i++;
            j++;
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }

}

/// Fields NetKitty keeps in a record's `extraJson`. The core stores that JSON as it is and
/// other clients pass it through, so these need no schema change.
public static class ExtraFields
{
    /// A trimmed, non-empty string under `key`, or null.
    public static string? String(string key, string? json) =>
        Object(json).TryGetPropertyValue(key, out var node) && node is JsonValue value
            && value.TryGetValue<string>(out var text)
            ? Words.Trimmed(text)
            : null;

    public static bool? Bool(string key, string? json) =>
        Object(json).TryGetPropertyValue(key, out var node) && node is JsonValue value
            && value.TryGetValue<bool>(out var flag) ? flag : null;

    /// The JSON with `key` set, or removed when the value is null or blank. Other keys stay.
    public static string Setting(string key, string? value, string? json)
    {
        var obj = Object(json);
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed)) obj.Remove(key);
        else obj[key] = trimmed;
        return Write(obj);
    }

    public static string SettingBool(string key, bool? value, string? json)
    {
        var obj = Object(json);
        if (value is null) obj.Remove(key);
        else obj[key] = value.Value;
        return Write(obj);
    }

    static string Write(JsonObject obj)
    {
        if (obj.Count == 0) return "";
        var sorted = new JsonObject();
        foreach (var pair in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
            sorted[pair.Key] = pair.Value?.DeepClone();
        return sorted.ToJsonString();
    }

    static JsonObject Object(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new JsonObject();
        try { return JsonNode.Parse(json) as JsonObject ?? new JsonObject(); }
        catch (JsonException) { return new JsonObject(); }
    }
}

/// Records from the core compare their arrays by reference. These compare by value, to tell
/// whether an edit changed anything.
public static class RecordEquality
{
    public static bool Same<T>(T? a, T? b) where T : class =>
        a is null || b is null ? ReferenceEquals(a, b)
            : JsonSerializer.Serialize(a) == JsonSerializer.Serialize(b);
}

/// Line ends as the core and OpenSSH expect them.
public static class LineEnds
{
    /// `\n` only. A WinUI multi-line TextBox keeps line breaks as a bare `\r`, so a key pasted
    /// into it read as one long line and failed ("Can’t read this OpenSSH key"); a file saved
    /// on Windows brings `\r\n`.
    public static string Unix(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');
}
