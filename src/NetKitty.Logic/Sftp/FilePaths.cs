using System.Text;

namespace NetKitty.Logic.Sftp;

/// How a side of the SFTP tab spells paths. A host is always POSIX; this PC is Windows,
/// except when the tests run on the Mac, where the local pane is POSIX too.
public enum PathStyle { Posix, Windows }

/// A folder in a path bar, and where clicking it goes.
public sealed record Crumb(string Name, string Path);

/// Path text for either style, without touching any disk, so that Windows paths are
/// tested on the Mac. Remote paths go through here as POSIX whatever the local rules are.
public static class FilePaths
{
    /// The local style of the machine this runs on.
    public static PathStyle Native => OperatingSystem.IsWindows() ? PathStyle.Windows : PathStyle.Posix;

    /// "This PC": the top of a Windows pane, which lists the drives. Its path is empty.
    public const string ComputerPath = "";
    public const string ComputerName = "This PC";

    /// Where a pane starts above everything: `/`, or This PC on Windows.
    public static string Top(PathStyle style) => style == PathStyle.Windows ? ComputerPath : "/";

    public static bool StringsEqual(string a, string b, PathStyle style) =>
        string.Equals(a, b, style == PathStyle.Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// One spelling per folder: Windows separators become `\`, doubled separators go, and
    /// so does a trailing one, except on a root.
    public static string Normalize(string path, PathStyle style)
    {
        if (style == PathStyle.Posix)
        {
            if (path.Length == 0) return path;
            var builder = new StringBuilder(path.Length);
            foreach (var c in path)
            {
                if (c == '/' && builder.Length > 0 && builder[^1] == '/') continue;
                builder.Append(c);
            }
            while (builder.Length > 1 && builder[^1] == '/') builder.Length--;
            return builder.ToString();
        }
        var p = path.Replace('/', '\\');
        if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) p = @"\\" + p[8..];
        else if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) p = p[4..];
        var unc = p.StartsWith(@"\\", StringComparison.Ordinal);
        var body = unc ? p[2..] : p;
        var parts = body.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return ComputerPath;
        if (unc)
        {
            if (parts.Length < 2) return @"\\" + parts[0] + @"\";
            return @"\\" + string.Join('\\', parts.Take(2)) + @"\" + string.Join('\\', parts.Skip(2));
        }
        var first = parts[0];
        if (first.Length == 2 && first[1] == ':' && char.IsAsciiLetter(first[0]))
        {
            first = char.ToUpperInvariant(first[0]) + ":";
            return first + @"\" + string.Join('\\', parts.Skip(1));
        }
        // A relative path: kept as written, minus the doubled separators.
        return string.Join('\\', parts);
    }

    /// `C:\`, `\\server\share\`, `/`, or null for a path with no root.
    public static string? Root(string path, PathStyle style)
    {
        if (style == PathStyle.Posix) return path.StartsWith('/') ? "/" : null;
        var p = Normalize(path, style);
        if (p.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var parts = p[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 2 ? @"\\" + parts[0] + @"\" + parts[1] + @"\" : null;
        }
        return p.Length >= 3 && p[1] == ':' && p[2] == '\\' ? p[..3] : null;
    }

    public static string Join(string directory, string name, PathStyle style)
    {
        var separator = style == PathStyle.Windows ? '\\' : '/';
        if (directory.Length == 0) return style == PathStyle.Posix ? "/" + name : name;
        return directory[^1] == separator ? directory + name : directory + separator + name;
    }

    /// The folder above. Above a Windows drive or share is This PC; above `/` is `/`.
    public static string Parent(string path, PathStyle style)
    {
        if (style == PathStyle.Posix)
        {
            if (path == "/") return "/";
            var trimmed = path.Length > 1 ? path.TrimEnd('/') : path;
            if (trimmed.Length == 0) return "/";
            var slash = trimmed.LastIndexOf('/');
            return slash <= 0 ? "/" : trimmed[..slash];
        }
        var p = Normalize(path, style);
        if (p.Length == 0) return ComputerPath;
        var root = Root(p, style);
        if (root is null || FilePaths.StringsEqual(p, root, style)) return ComputerPath;
        var cut = p.LastIndexOf('\\');
        var parent = p[..cut];
        return parent.Length + 1 <= root.Length ? root : parent;
    }

    /// True where there is no folder above to go to.
    public static bool IsTop(string path, PathStyle style) =>
        style == PathStyle.Windows ? Normalize(path, style).Length == 0 : path == "/";

    /// The last component, as a crumb or a title shows it.
    public static string Name(string path, PathStyle style)
    {
        if (style == PathStyle.Posix)
        {
            if (path == "/" || path.Length == 0) return path;
            var trimmed = path.TrimEnd('/');
            return trimmed[(trimmed.LastIndexOf('/') + 1)..];
        }
        var p = Normalize(path, style);
        if (p.Length == 0) return ComputerName;
        var root = Root(p, style);
        if (root is not null && StringsEqual(p, root, style)) return root.TrimEnd('\\');
        return p[(p.LastIndexOf('\\') + 1)..];
    }

    /// Each folder from the top to here, with the path it leads to: `/` first on a host,
    /// This PC and then the drive on Windows.
    public static IReadOnlyList<Crumb> Crumbs(string path, PathStyle style)
    {
        var result = new List<Crumb>();
        if (style == PathStyle.Posix)
        {
            result.Add(new Crumb("/", "/"));
            var current = "";
            foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                current += "/" + part;
                result.Add(new Crumb(part, current));
            }
            return result;
        }
        result.Add(new Crumb(ComputerName, ComputerPath));
        var p = Normalize(path, style);
        var root = Root(p, style);
        if (root is null) return result;
        result.Add(new Crumb(root.TrimEnd('\\'), root));
        var at = root;
        foreach (var part in p[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            at = Join(at, part, style);
            result.Add(new Crumb(part, at));
        }
        return result;
    }

    /// True when `path` is `folder` or somewhere under it. A folder can't be copied there:
    /// the copy would keep finding itself.
    public static bool IsSameOrInside(string path, string folder, PathStyle style)
    {
        var separator = style == PathStyle.Windows ? '\\' : '/';
        var a = Normalize(path, style);
        var b = Normalize(folder, style);
        if (StringsEqual(a, b, style)) return true;
        if (b == Top(style)) return true;
        var prefix = b.TrimEnd(separator) + separator;
        return a.StartsWith(prefix, style == PathStyle.Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }
}

/// POSIX paths on the remote side, as `RemotePath` on the Mac.
public static class RemotePath
{
    public static string Join(string directory, string name) => FilePaths.Join(directory, name, PathStyle.Posix);
    public static string Parent(string path) => FilePaths.Parent(path, PathStyle.Posix);
    public static IReadOnlyList<Crumb> Crumbs(string path) => FilePaths.Crumbs(path, PathStyle.Posix);
    public static bool IsSameOrInside(string path, string folder) => FilePaths.IsSameOrInside(path, folder, PathStyle.Posix);

    /// `rwxr-xr-x` for the low nine bits.
    public static string ModeString(uint mode)
    {
        const string letters = "rwxrwxrwx";
        var chars = new char[9];
        for (var bit = 0; bit < 9; bit++)
            chars[bit] = (mode & (1u << (8 - bit))) != 0 ? letters[bit] : '-';
        return new string(chars);
    }

    /// `drwxr-xr-x`, with the type letter in front as `ls` writes it.
    public static string? ModeText(uint? permissions, bool isDirectory, bool isLink = false) =>
        permissions is { } mode ? (isLink ? "l" : isDirectory ? "d" : "-") + ModeString(mode) : null;

    /// `755` for the low nine bits.
    public static string Octal(uint mode) => Convert.ToString(mode & 0x1FF, 8).PadLeft(3, '0');

    /// A remote name is what the server says it is. It becomes a local file name only if it
    /// cannot leave the chosen folder or mean something else to Windows: otherwise a hostile
    /// server could write anywhere the app can. On top of the Mac's checks this refuses what
    /// Windows reads specially: `C:x` and `name:stream`, device names such as `CON` or
    /// `nul.txt`, and a trailing dot or space, which Windows drops so the name changes.
    public static string? SafeLocalName(string name)
    {
        if (name.Length == 0 || name == "." || name == "..") return null;
        if (Encoding.UTF8.GetByteCount(name) > 255) return null;
        if (name.Contains('/') || name.Contains('\\')) return null;
        if (UntrustedText.ContainsHidden(name)) return null;
        if (FileNames.HasWindowsProblem(name)) return null;
        return name;
    }
}

/// Names the user types for a new folder or a rename.
public static class FileNames
{
    static readonly char[] WindowsReserved = ['\\', '/', ':', '*', '?', '"', '<', '>', '|'];

    static readonly HashSet<string> DeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    /// True for a name Windows would refuse or read as something else.
    public static bool HasWindowsProblem(string name) => WindowsProblem(name) is not null;

    static string? WindowsProblem(string name)
    {
        if (name.IndexOfAny(WindowsReserved) >= 0) return "A name can’t hold any of \\ / : * ? \" < > |";
        if (name.Any(c => c < ' ')) return "A name can’t hold control characters.";
        if (name.EndsWith('.') || name.EndsWith(' ')) return "A name can’t end with a dot or a space.";
        var dot = name.IndexOf('.');
        var stem = (dot < 0 ? name : name[..dot]).TrimEnd(' ');
        if (DeviceNames.Contains(stem)) return $"“{stem}” is a name Windows keeps for a device.";
        return null;
    }

    /// Why `name` can't be used in a folder of this style, or null when it can. Leading
    /// and trailing spaces are not part of the name; `Clean` drops them.
    public static string? Problem(string name, PathStyle style)
    {
        var trimmed = Clean(name);
        if (trimmed.Length == 0) return "Type a name.";
        if (trimmed.Contains('/') || trimmed == "." || trimmed == "..") return "A name can’t hold a slash or be . or ..";
        if (UntrustedText.ContainsHidden(trimmed)) return "A name can’t hold control characters.";
        if (Encoding.UTF8.GetByteCount(trimmed) > 255) return "That name is too long.";
        return style == PathStyle.Windows ? WindowsProblem(trimmed) : null;
    }

    public static string Clean(string name) => name.Trim(' ');
}
