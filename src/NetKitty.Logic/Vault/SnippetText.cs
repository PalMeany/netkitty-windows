using System.Text;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Vault;

/// Sending a snippet to a terminal, finding one, and its package and targets.
public static class SnippetText
{
    public const string PackageKey = "netkittyPackage";

    /// What goes to the shell. Line breaks become carriage returns, as typed keys would.
    /// Pasting leaves the last line for the user to finish; running presses Return.
    public static byte[] Bytes(string script, bool run)
    {
        var text = script.Replace("\r\n", "\n");
        text = text.TrimEnd('\n').Replace('\n', '\r');
        if (run) text += "\r";
        return Encoding.UTF8.GetBytes(text);
    }

    /// Snippets whose label, tags, script or package hold every word of the query.
    public static List<SnippetRecord> Filter(IEnumerable<SnippetRecord> snippets, string query) =>
        snippets.Where(s => Words.MatchesAll(query, new[] { s.Label, s.Script, Package(s) }.Concat(s.Tags).ToArray())).ToList();

    /// The first line, for a list row.
    public static string Preview(string script, int limit = 80)
    {
        var line = script.Split('\n', '\r').FirstOrDefault(l => l.Length > 0) ?? "";
        line = line.Trim();
        return line.Length > limit ? line[..(limit - 1)] + "…" : line;
    }

    /// A snippet's package: the folder it is listed under, kept in `ExtraJson`.
    public static string? Package(SnippetRecord snippet) => ExtraFields.String(PackageKey, snippet.ExtraJson);

    public static SnippetRecord WithPackage(this SnippetRecord snippet, string? package) =>
        snippet with { ExtraJson = ExtraFields.Setting(PackageKey, package, snippet.ExtraJson) };

    /// What a snippet's card is called: its label, or the script's first line.
    public static string Title(SnippetRecord snippet) =>
        snippet.Label.Length == 0 ? Preview(snippet.Script, 40) : snippet.Label;

    /// Snippets with no package first, then each package by name. Packages and the snippets in
    /// them follow the sort.
    public static List<(string? Package, List<SnippetRecord> Snippets)> Grouped(IEnumerable<SnippetRecord> snippets, HostSort sort = HostSort.NameAscending)
    {
        var list = snippets.ToList();
        List<SnippetRecord> Ordered(IEnumerable<SnippetRecord> items) => VaultListing.Sorted(items, sort, Title, s => s.ItemId());
        var result = new List<(string?, List<SnippetRecord>)>();
        var loose = list.Where(s => Package(s) is null).ToList();
        if (loose.Count > 0) result.Add((null, Ordered(loose)));
        var names = VaultListing.Sorted(list.Select(Package).OfType<string>().Distinct(), sort, n => n);
        foreach (var name in names) result.Add((name, Ordered(list.Where(s => Package(s) == name))));
        return result;
    }

    /// A snippet's targets that still name a saved host, in order and once each.
    public static List<string> LiveTargets(IEnumerable<string> ids, IEnumerable<HostRecord> hosts)
    {
        var saved = hosts.Select(h => h.Id).OfType<string>().ToHashSet();
        var seen = new HashSet<string>();
        return ids.Where(id => saved.Contains(id) && seen.Add(id)).ToList();
    }

    public static List<string> Packages(IEnumerable<SnippetRecord> snippets) =>
        snippets.Select(Package).OfType<string>().Distinct().OrderBy(n => n, NaturalComparer.Instance).ToList();
}
