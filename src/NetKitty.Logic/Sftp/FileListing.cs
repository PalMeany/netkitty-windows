using System.Globalization;

namespace NetKitty.Logic.Sftp;

public enum FileColumn { Name, Modified, Size, Kind }

/// Which column a pane sorts by, and which way.
public readonly record struct FileSort(FileColumn Column = FileColumn.Name, bool Ascending = true)
{
    public FileSort() : this(FileColumn.Name, true) { }

    /// A click on a column header: the same column turns round, another starts A to Z.
    public FileSort Toggled(FileColumn column) =>
        column == Column ? this with { Ascending = !Ascending } : new FileSort(column, true);
}

/// A row as the table sorts and filters it.
public sealed record FileRow(string Name, bool IsDirectory, DateTimeOffset? Modified, long? Size, bool IsLink = false)
{
    public string Kind => FileListing.Kind(Name, IsDirectory, IsLink);
}

/// Why a pane with a filter shows nothing, for its empty state.
public abstract record FilterResult
{
    /// Something to show, or no filter typed.
    public sealed record Showing : FilterResult;
    /// Nothing matches. `Hidden` counts matches among the hidden files left out.
    public sealed record NoMatches(int Hidden) : FilterResult;

    public static readonly FilterResult ShowingAll = new Showing();
}

/// What both SFTP panes share, as `FileListing` on the Mac: the same columns, sort and
/// filter, as in Termius, whatever side of the connection a file is on.
public static class FileListing
{
    /// Names as Explorer and Finder order them: case aside, and `file9` before `file10`.
    public static StringComparer NameComparer =>
        StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.NumericOrdering | CompareOptions.IgnoreCase);

    /// "folder", "alias", the extension in lower case, or "file", as the Kind column says.
    public static string Kind(string name, bool isDirectory, bool isLink = false)
    {
        if (isLink) return "alias";
        if (isDirectory) return "folder";
        var dot = name.LastIndexOf('.');
        // No dot, a dotfile such as `.bashrc`, or a name ending in a dot has no extension.
        if (dot <= 0 || dot == name.Length - 1) return "file";
        return name[(dot + 1)..].ToLowerInvariant();
    }

    /// Folders stay above files whichever way a column sorts, as in Explorer and Termius.
    /// Kind puts aliases next, then plain files, then files by extension. Rows that tie on
    /// the column go by name, A to Z either way, so the order never shuffles.
    public static List<T> Sorted<T>(IEnumerable<T> items, FileSort sort, Func<T, FileRow> row)
    {
        var names = NameComparer;
        var list = items.Select(item => (item, row: row(item))).ToList();
        list.Sort((a, b) =>
        {
            var ra = a.row;
            var rb = b.row;
            if (ra.IsDirectory != rb.IsDirectory) return ra.IsDirectory ? -1 : 1;
            var order = sort.Column switch
            {
                FileColumn.Name => names.Compare(ra.Name, rb.Name),
                FileColumn.Modified => (ra.Modified ?? DateTimeOffset.MinValue).CompareTo(rb.Modified ?? DateTimeOffset.MinValue),
                FileColumn.Size => (ra.Size ?? -1).CompareTo(rb.Size ?? -1),
                _ => CompareKinds(ra, rb, names),
            };
            if (order != 0) return sort.Ascending ? order : -order;
            var byName = names.Compare(ra.Name, rb.Name);
            return byName != 0 ? byName : string.CompareOrdinal(ra.Name, rb.Name);
        });
        return list.Select(pair => pair.item).ToList();
    }

    /// Folders, aliases, plain files, then extensions A to Z.
    static int CompareKinds(FileRow a, FileRow b, StringComparer names)
    {
        static int Rank(FileRow row) => row.IsDirectory ? 0 : row.IsLink ? 1 : row.Kind == "file" ? 2 : 3;
        var ra = Rank(a);
        var rb = Rank(b);
        return ra != rb ? ra.CompareTo(rb) : names.Compare(a.Kind, b.Kind);
    }

    /// A dotfile, as Unix tools hide it.
    public static bool IsDotfile(string name) => name.StartsWith('.') && name != "..";

    /// The Filter field: names holding the text, case aside. Hidden files go unless shown;
    /// by default that means dotfiles, and a local pane passes Windows' hidden flag too.
    public static List<T> Visible<T>(
        IEnumerable<T> items, string filter, bool showsHidden, Func<T, string> name, Func<T, bool>? isHidden = null)
    {
        var needle = filter.Trim();
        isHidden ??= item => IsDotfile(name(item));
        return items.Where(item =>
        {
            if (!showsHidden && isHidden(item)) return false;
            return needle.Length == 0 || name(item).Contains(needle, StringComparison.CurrentCultureIgnoreCase);
        }).ToList();
    }

    public static FilterResult Filter<T>(
        IReadOnlyCollection<T> items, string filter, bool showsHidden, Func<T, string> name, Func<T, bool>? isHidden = null)
    {
        if (filter.Trim().Length == 0) return FilterResult.ShowingAll;
        if (Visible(items, filter, showsHidden, name, isHidden).Count > 0) return FilterResult.ShowingAll;
        var hidden = showsHidden ? 0 : Visible(items, filter, true, name, isHidden).Count;
        return new FilterResult.NoMatches(hidden);
    }

    /// What the empty pane says under "No files match".
    public static string NoMatchesMessage(int hidden) => hidden switch
    {
        0 => "Nothing in this folder has that in its name.",
        1 => "One hidden file matches. Show hidden files to see it.",
        _ => $"{hidden} hidden files match. Show hidden files to see them.",
    };

    /// The pane's empty-state title for a filter that matches nothing.
    public static string NoMatchesTitle(string filter) =>
        $"No files match “{UntrustedText.SingleLine(filter, 40)}”";
}
