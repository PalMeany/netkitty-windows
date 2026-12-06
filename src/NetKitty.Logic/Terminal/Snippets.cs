using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

/// The snippets listed under one package; `Package` is null for those with none.
public sealed record SnippetGroup(string? Package, IReadOnlyList<SnippetRecord> Snippets);

/// Sending a snippet to a terminal, and finding one.
public static class SnippetText
{
    /// What goes to the shell. Line breaks become carriage returns, as typed keys would.
    /// Pasting leaves the last line for the user to finish; running presses Return.
    public static byte[] Bytes(string script, bool run)
    {
        var text = script.Replace("\r\n", "\n");
        text = text.TrimEnd('\n');
        text = text.Replace('\n', '\r');
        if (run) text += "\r";
        return Encoding.UTF8.GetBytes(text);
    }

    /// Snippets whose label, tags or script hold every word of the query.
    public static IReadOnlyList<SnippetRecord> Filter(IReadOnlyList<SnippetRecord> snippets, string query)
    {
        var words = TerminalText.Words(query);
        if (words.Length == 0) return snippets;
        return snippets.Where(snippet =>
        {
            var haystack = string.Join(" ", new[] { snippet.Label, snippet.Script }.Concat(snippet.Tags ?? []))
                .ToLowerInvariant();
            return words.All(haystack.Contains);
        }).ToList();
    }

    /// The first line, for a list row.
    public static string Preview(string script, int limit = 80)
    {
        // As Swift's split, empty lines are skipped: the first line with anything on it.
        var line = script.Split(['\n', '\r', '\u000B', '\u000C', '\u0085', '\u2028', '\u2029'],
            StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        var trimmed = TerminalText.TrimSpaces(line);
        return TerminalText.CharacterCount(trimmed) > limit
            ? TerminalText.PrefixCharacters(trimmed, limit - 1) + "…"
            : trimmed;
    }

    /// Snippets with no package first, then each package by name. Packages and the snippets
    /// in them follow the sort, A–z, or Z–a with `descending`.
    public static IReadOnlyList<SnippetGroup> Grouped(IReadOnlyList<SnippetRecord> snippets, bool descending = false)
    {
        List<SnippetRecord> Ordered(IEnumerable<SnippetRecord> items) =>
            TerminalText.SortedByName(items, descending, Title, s => s.Id ?? "");
        var result = new List<SnippetGroup>();
        var loose = snippets.Where(s => s.Package() is null).ToList();
        if (loose.Count > 0) result.Add(new SnippetGroup(null, Ordered(loose)));
        var byPackage = snippets.Where(s => s.Package() is not null).GroupBy(s => s.Package()!);
        foreach (var group in TerminalText.SortedByName(byPackage, descending, g => g.Key))
            result.Add(new SnippetGroup(group.Key, Ordered(group)));
        return result;
    }

    /// What a snippet's card is called: its label, or the script's first line.
    public static string Title(SnippetRecord snippet) =>
        snippet.Label.Length == 0 ? Preview(snippet.Script, 40) : snippet.Label;

    /// A snippet's targets that still name a saved host, in order and once each. Targets may
    /// dangle, because hosts sync on their own and may have been deleted.
    public static IReadOnlyList<string> LiveTargets(IEnumerable<string>? ids, IEnumerable<HostRecord> hosts)
    {
        var saved = hosts.Select(h => h.Id).OfType<string>().ToHashSet();
        var seen = new HashSet<string>();
        return (ids ?? []).Where(id => saved.Contains(id) && seen.Add(id)).ToList();
    }

    /// Every package in use, once each, in name order.
    public static IReadOnlyList<string> Packages(IEnumerable<SnippetRecord> snippets)
    {
        var names = snippets.Select(s => s.Package()).OfType<string>().Distinct().ToList();
        names.Sort(TerminalText.StandardCompare);
        return names;
    }
}

/// A snippet's package: the folder it is listed under. It lives in `ExtraJson`, which the
/// core keeps as it is and other clients pass through, so no schema change is needed.
public static class SnippetPackageExtensions
{
    public const string PackageKey = "netkittyPackage";

    public static string? Package(this SnippetRecord snippet) =>
        TerminalExtraFields.String(PackageKey, snippet.ExtraJson);

    /// The snippet in `package`, or in none with null or blank. Other fields in its JSON stay.
    public static SnippetRecord WithPackage(this SnippetRecord snippet, string? package) =>
        snippet with { ExtraJson = TerminalExtraFields.Setting(PackageKey, package, snippet.ExtraJson) };
}

/// One command NetKitty sent, and to which host.
public sealed record CommandHistoryEntry(string Command, string HostLabel, DateTimeOffset Date)
{
    public string Id => Command;
}

/// What NetKitty itself sent to terminals: snippets and commands from the side panel.
/// Keystrokes are never recorded, because a password typed at a prompt would end up here.
/// In memory only. Call from the UI thread.
public sealed class CommandHistory : ObservableObject
{
    public const int Limit = 100;

    readonly Func<DateTimeOffset> now;
    IReadOnlyList<CommandHistoryEntry> entries = [];

    public CommandHistory(Func<DateTimeOffset>? now = null) => this.now = now ?? (() => DateTimeOffset.Now);

    /// Newest first.
    public IReadOnlyList<CommandHistoryEntry> Entries
    {
        get => entries;
        private set => SetProperty(ref entries, value);
    }

    /// Running a command again moves it to the top.
    public void Record(string command, string hostLabel)
    {
        var trimmed = command.Trim();
        if (trimmed.Length == 0) return;
        var next = entries.Where(e => e.Command != trimmed).ToList();
        next.Insert(0, new CommandHistoryEntry(trimmed, hostLabel, now()));
        if (next.Count > Limit) next.RemoveRange(Limit, next.Count - Limit);
        Entries = next;
    }

    public IReadOnlyList<CommandHistoryEntry> Matching(string query)
    {
        var trimmed = TerminalText.TrimSpaces(query).ToLowerInvariant();
        if (trimmed.Length == 0) return entries;
        return entries.Where(e => e.Command.ToLowerInvariant().Contains(trimmed)).ToList();
    }

    public void Clear() => Entries = [];
}
