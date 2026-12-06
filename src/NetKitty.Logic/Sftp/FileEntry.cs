using System.Globalization;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Sftp;

public enum FileEntryKind { File, Directory, Symlink, Other, Drive }

/// A file or folder in either pane: on this PC, or on a host. Remote names are untrusted;
/// `DisplayName` is the only form to show, and `Name` never becomes a local path without
/// going through `RemotePath.SafeLocalName`.
public sealed record FileEntry
{
    public required string Name { get; init; }
    /// Where it is, in the style of its side. Empty for a remote entry with an unsafe name.
    public required string Path { get; init; }
    public required FileEntryKind Kind { get; init; }
    public long? Size { get; init; }
    public DateTimeOffset? Modified { get; init; }
    /// The low nine mode bits, for the line under the name.
    public uint? Permissions { get; init; }
    /// Left out unless Show Hidden Files is on: a dotfile, or Windows' hidden flag.
    public bool IsHidden { get; init; }
    /// The server sent a name no file should have. Listed, flagged, never acted on.
    public bool UnsafeName { get; init; }
    /// The `..` row at the top of the table: the folder above, not something in this one.
    public bool IsParent { get; init; }
    /// For a drive under This PC: what kind of drive, as the Kind column says it.
    public string? DriveKind { get; init; }
    /// A symlink known to lead to a folder. Unknown until it is followed.
    public bool LinksToDirectory { get; init; }

    /// A row's identity. An entry with an unsafe name has an empty path, and there can be
    /// several, so its name stands in.
    public string RowId => UnsafeName ? "unsafe:" + Name : IsParent ? "parent:" + Path : Path;

    public bool IsDirectory => Kind is FileEntryKind.Directory or FileEntryKind.Drive;
    public bool IsLink => Kind == FileEntryKind.Symlink;
    public bool CanOpenAsFolder => IsDirectory || IsParent || (IsLink && LinksToDirectory);

    public FileRow Row => new(Name, IsDirectory, Modified, Size, IsLink);

    // What the columns show.

    public string DisplayName => IsParent ? ".." : UntrustedText.Visible(Name);
    public string KindText => IsParent ? "" : DriveKind ?? FileListing.Kind(Name, IsDirectory, IsLink);
    public string SizeText => IsParent ? "" : FileText.Size(Size, IsDirectory && Kind != FileEntryKind.Drive);
    public string DateText => FileText.Date(Modified);
    public string? ModeText => RemotePath.ModeText(Permissions, IsDirectory, IsLink);
    /// Hidden files are drawn dimmed, as Termius does.
    public bool IsDimmed => IsHidden && !IsParent;
    /// What hovering an unsafe row explains.
    public string? UnsafeTip => UnsafeName
        ? "The server sent a name no file should have, so NetKitty won’t open, download or change this."
        : null;
    /// Which icon the name cell shows.
    public bool ShowsFolderIcon => !UnsafeName && IsDirectory && Kind != FileEntryKind.Drive;
    public bool ShowsDriveIcon => !UnsafeName && Kind == FileEntryKind.Drive;
    public bool ShowsLinkIcon => !UnsafeName && IsLink;
    public bool ShowsFileIcon => !UnsafeName && !IsDirectory && !IsLink;

    public static FileEntry FromRemote(RemoteEntry entry) => new()
    {
        Name = entry.Name,
        Path = entry.UnsafeName ? "" : entry.Path,
        Kind = entry.Kind switch
        {
            RemoteEntryKind.Directory => FileEntryKind.Directory,
            RemoteEntryKind.Symlink => FileEntryKind.Symlink,
            RemoteEntryKind.File => FileEntryKind.File,
            _ => FileEntryKind.Other,
        },
        Size = entry.Size is { } size ? (long)Math.Min(size, long.MaxValue) : null,
        Modified = entry.ModifiedSecs is { } secs ? DateTimeOffset.FromUnixTimeSeconds(secs) : null,
        Permissions = entry.Permissions is { } mode ? mode & 0x1FF : null,
        IsHidden = FileListing.IsDotfile(entry.Name),
        UnsafeName = entry.UnsafeName,
    };

    /// The `..` row for a folder whose parent is `parent`.
    public static FileEntry ParentRow(string parent) => new()
    {
        Name = "..", Path = parent, Kind = FileEntryKind.Directory, IsParent = true,
    };
}

/// Column text.
public static class FileText
{
    public static string Date(DateTimeOffset? date) =>
        date is { } value ? value.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) : "";

    /// `--` for a folder, as Termius shows it; sizes as Explorer counts them, in 1024s.
    public static string Size(long? size, bool isDirectory)
    {
        if (isDirectory) return "--";
        if (size is not { } bytes) return "";
        if (bytes < 1024) return bytes == 1 ? "1 byte" : $"{bytes} bytes";
        string[] units = ["KB", "MB", "GB", "TB", "PB", "EB"];
        double value = bytes;
        var unit = -1;
        do { value /= 1024; unit++; } while (value >= 1024 && unit < units.Length - 1);
        var format = value < 10 ? "0.#" : "0";
        return value.ToString(format, CultureInfo.CurrentCulture) + " " + units[unit];
    }
}

/// Back and forward through folders, as a browser does.
public sealed class NavigationHistory
{
    readonly List<string> back = [];
    readonly List<string> forward = [];

    public IReadOnlyList<string> Back => back;
    public IReadOnlyList<string> Forward => forward;
    public bool CanGoBack => back.Count > 0;
    public bool CanGoForward => forward.Count > 0;

    /// Moving somewhere new drops the forward list.
    public void Visit(string current, string next)
    {
        if (current == next) return;
        back.Add(current);
        forward.Clear();
    }

    public string? GoBack(string current)
    {
        if (back.Count == 0) return null;
        var previous = back[^1];
        back.RemoveAt(back.Count - 1);
        forward.Add(current);
        return previous;
    }

    public string? GoForward(string current)
    {
        if (forward.Count == 0) return null;
        var next = forward[^1];
        forward.RemoveAt(forward.Count - 1);
        back.Add(current);
        return next;
    }

    public void Clear()
    {
        back.Clear();
        forward.Clear();
    }
}
