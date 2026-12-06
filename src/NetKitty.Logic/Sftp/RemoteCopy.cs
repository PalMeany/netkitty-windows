using System.Text;
using System.Text.Json;

namespace NetKitty.Logic.Sftp;

/// What to do with an item whose name is already taken where it is going.
public enum ConflictChoice
{
    /// Write over the file; merge into the folder.
    Replace,
    /// Leave what is there, and don't copy this one.
    Skip,
    /// Copy under a free name, as Explorer's and Finder's Keep Both do.
    KeepBoth,
}

/// Names, progress and drag payloads for copies, as `RemoteCopy` on the Mac.
public static class RemoteCopy
{
    static StringComparer NameComparer(PathStyle style) =>
        style == PathStyle.Windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// A free name beside `taken`: `report 2.pdf`, `report 3.pdf`, and `.bashrc 2` for a
    /// dotfile, whose dot is not an extension.
    public static string KeepBothName(string name, ISet<string> taken)
    {
        if (!taken.Contains(name)) return name;
        var dot = name.LastIndexOf('.');
        var hasExtension = dot > 0 && dot < name.Length - 1;
        var stem = hasExtension ? name[..dot] : name;
        var suffix = hasExtension ? name[dot..] : "";
        for (var number = 2; ; number++)
        {
            var candidate = $"{stem} {number}{suffix}";
            if (!taken.Contains(candidate)) return candidate;
        }
    }

    /// The name each item lands under, or null to leave it out. Names are claimed in order,
    /// so two items kept both never get the same new name. Windows names ignore case.
    public static IReadOnlyList<string?> Plan(
        IEnumerable<string> names, IEnumerable<string> existing, ConflictChoice choice, PathStyle style = PathStyle.Posix)
    {
        var taken = new HashSet<string>(existing, NameComparer(style));
        var result = new List<string?>();
        foreach (var name in names)
        {
            if (taken.Contains(name))
            {
                switch (choice)
                {
                    case ConflictChoice.Skip:
                        result.Add(null);
                        continue;
                    case ConflictChoice.Replace:
                        result.Add(name);
                        continue;
                    default:
                        var free = KeepBothName(name, taken);
                        taken.Add(free);
                        result.Add(free);
                        continue;
                }
            }
            taken.Add(name);
            result.Add(name);
        }
        return result;
    }

    /// Which of `names` are already taken in a folder holding `existing`.
    public static IReadOnlyList<string> Collisions(IEnumerable<string> names, IEnumerable<string> existing, PathStyle style)
    {
        var taken = new HashSet<string>(existing, NameComparer(style));
        return names.Where(taken.Contains).ToList();
    }

    /// A copy between hosts goes down from the source and then up to the target, so the bar
    /// fills in two halves: the first for the download, the second for the upload.
    public static (ulong Done, ulong? Total) Progress(bool upload, ulong done, ulong? total)
    {
        if (total is not { } whole) return (done, null);
        if (whole > ulong.MaxValue / 2) return (Math.Min(done, whole), whole);
        return (upload ? whole + Math.Min(done, whole) : Math.Min(done, whole), whole * 2);
    }

    /// A private folder for one file on its way through. The name says nothing about the
    /// file, so nothing a server sends ever becomes a local path.
    public static string MakeStaging(string root)
    {
        var folder = Path.Combine(root, "netkitty-copy-" + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
        else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return folder;
    }
}

/// What a row dragged inside the app carries: which pane, and which rows. A drop looks the
/// entries up in that pane again rather than trusting anything in the drag.
public sealed record SftpDragPayload(Guid Pane, IReadOnlyList<string> Rows)
{
    /// The data format on the drag, which only NetKitty reads.
    public const string Format = "NetKitty.SftpRows";

    public string Encode() => JsonSerializer.Serialize(new Wire(Pane, Rows.ToArray()));

    public static SftpDragPayload? Decode(string? text)
    {
        if (string.IsNullOrEmpty(text) || Encoding.UTF8.GetByteCount(text) > 1 << 20) return null;
        try
        {
            var wire = JsonSerializer.Deserialize<Wire>(text);
            return wire?.Rows is { Length: > 0 } rows ? new SftpDragPayload(wire.Pane, rows) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    sealed record Wire(Guid Pane, string[] Rows);
}
