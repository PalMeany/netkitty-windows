using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

/// Fields NetKitty keeps in a record's `ExtraJson`, as `ExtraFields` on the Mac. The core
/// stores that JSON as it is and other clients pass it through, so these need no schema
/// change.
///
/// The terminal area's own copy: the vault area owns the shared one on Windows, and the two
/// read and write the same JSON.
internal static class TerminalExtraFields
{
    static readonly JsonSerializerOptions Compact = new()
    {
        WriteIndented = false,
        // Keeps names in other scripts readable in the stored JSON; still valid JSON.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// A trimmed, non-empty string under `key`, or null.
    public static string? String(string key, string? json)
    {
        if (Object(json)[key] is not JsonValue value || !value.TryGetValue(out string? text)) return null;
        var trimmed = TerminalText.TrimSpaces(text);
        return trimmed.Length == 0 ? null : trimmed;
    }

    /// The JSON with `key` set, or removed when the value is null or blank. Other keys stay,
    /// and keys are written sorted, as the Mac writes them.
    public static string Setting(string key, string? value, string? json)
    {
        var current = Object(json);
        var trimmed = value is null ? "" : TerminalText.TrimSpaces(value);
        if (trimmed.Length == 0) current.Remove(key);
        else current[key] = trimmed;
        if (current.Count == 0) return "";
        var sorted = new JsonObject();
        foreach (var pair in current.OrderBy(p => p.Key, StringComparer.Ordinal).ToList())
        {
            current.Remove(pair.Key);
            sorted[pair.Key] = pair.Value;
        }
        return sorted.ToJsonString(Compact);
    }

    static JsonObject Object(string? json)
    {
        if (string.IsNullOrEmpty(json)) return new JsonObject();
        try { return JsonNode.Parse(json) as JsonObject ?? new JsonObject(); }
        catch (JsonException) { return new JsonObject(); }
    }
}

/// A host's own terminal theme, kept in its `ExtraJson`.
public static class HostTerminalThemeExtensions
{
    public const string TerminalThemeKey = "netkittyTerminalTheme";

    /// The terminal theme this host always opens with, instead of the one in Settings.
    public static string? TerminalThemeId(this HostRecord host) =>
        TerminalExtraFields.String(TerminalThemeKey, host.ExtraJson);

    /// The host with its theme set, or cleared with null.
    public static HostRecord WithTerminalThemeId(this HostRecord host, string? themeId) =>
        host with { ExtraJson = TerminalExtraFields.Setting(TerminalThemeKey, themeId, host.ExtraJson) };
}

/// Small text helpers that match what the Swift code means by its trims and compares.
internal static class TerminalText
{
    /// Swift's `trimmingCharacters(in: .whitespaces)`: spaces and tabs, not line breaks.
    public static string TrimSpaces(string text)
    {
        static bool IsSpace(char c) => c == '\t' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;
        var start = 0;
        var end = text.Length;
        while (start < end && IsSpace(text[start])) start++;
        while (end > start && IsSpace(text[end - 1])) end--;
        return text[start..end];
    }

    /// Swift's `localizedStandardCompare`: the way Explorer and Finder order names, with
    /// numbers by value (`web-2` before `web-10`).
    public static int StandardCompare(string a, string b) =>
        string.Compare(a, b, CultureInfo.CurrentCulture, CompareOptions.NumericOrdering);

    /// Sorted by name, A–z or Z–a, as `VaultListing.sorted` on the Mac. Equal names keep a
    /// stable order through `tiebreak`, so cards never swap places on redraw.
    public static List<T> SortedByName<T>(
        IEnumerable<T> items, bool descending, Func<T, string> name, Func<T, string>? tiebreak = null)
    {
        int Compare(T a, T b)
        {
            var order = StandardCompare(name(a), name(b));
            if (order == 0 && tiebreak is not null) order = string.CompareOrdinal(tiebreak(a), tiebreak(b));
            return descending ? -order : order;
        }
        var list = items.ToList();
        // A stable sort, so equal items keep their order.
        return list.Select((item, index) => (item, index))
            .OrderBy(pair => pair, Comparer<(T item, int index)>.Create((x, y) =>
            {
                var order = Compare(x.item, y.item);
                return order != 0 ? order : x.index.CompareTo(y.index);
            }))
            .Select(pair => pair.item)
            .ToList();
    }

    /// The first `limit` user-perceived characters.
    public static string PrefixCharacters(string text, int limit)
    {
        var info = new StringInfo(text);
        return info.LengthInTextElements <= limit ? text : info.SubstringByTextElements(0, limit);
    }

    public static int CharacterCount(string text) => new StringInfo(text).LengthInTextElements;

    /// Lower-cased words, split on any white space, as Swift's
    /// `lowercased().split(whereSeparator: \.isWhitespace)`.
    public static string[] Words(string query) =>
        query.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
}
