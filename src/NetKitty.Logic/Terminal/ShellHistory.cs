using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

/// One command from a host's history, newest first in a list.
public sealed record ShellHistoryEntry(string Command, DateTimeOffset? Date)
{
    public string Id => Command;
}

/// One line of a history file, in file order, oldest first. `Date` is when it ran, if the
/// file says.
public sealed record ShellHistoryLine(string Command, DateTimeOffset? Date);

/// One file's lines and when the file last changed, for `ShellHistory.Merge`.
public sealed record ShellHistorySource(IReadOnlyList<ShellHistoryLine> Lines, DateTimeOffset? Modified);

/// What was read from a host.
/// <param name="Files">The files read, by name.</param>
/// <param name="Skipped">Files left out, and why.</param>
public sealed record ShellHistoryLoaded(
    IReadOnlyList<ShellHistoryEntry> Entries, IReadOnlyList<string> Files, IReadOnlyList<string> Skipped);

/// What `ShellHistory.LoadAsync` needs from a server: a small part of an SFTP session, so
/// tests need none. `SftpHistoryFiles` wraps the core's `ISftpSession`.
public interface IHistoryFileServer
{
    /// The absolute form of a path; `.` is the home folder.
    Task<string> Canonicalize(string path);
    Task<RemoteEntry> Stat(string path);
    /// Downloads a file to `localPath`.
    Task Download(string remotePath, string localPath, CancellationToken cancellation);
    Task Close();
}

/// The core's SFTP session as an `IHistoryFileServer`.
public sealed class SftpHistoryFiles(ISftpSession sftp) : IHistoryFileServer
{
    public Task<string> Canonicalize(string path) => sftp.Canonicalize(path);
    public Task<RemoteEntry> Stat(string path) => sftp.Stat(path);

    public async Task Download(string remotePath, string localPath, CancellationToken cancellation)
    {
        using var cancel = new CancelHandle();
        using var registration = cancellation.Register(cancel.Cancel);
        await sftp.Download(remotePath, localPath, null, cancel);
    }

    public Task Close() => sftp.Close();
}

/// A host's own shell history, read on request from `~/.zsh_history`, `~/.bash_history` and
/// fish's history over SFTP, for the History page of the terminal's side panel and for
/// autocomplete. Nothing is typed into or read from the terminal to get it, and nothing of
/// it is written anywhere: it lives in memory until NetKitty locks or quits.
public static class ShellHistory
{
    /// A command longer than this is more likely pasted data than something to run again.
    public const int CommandLimit = 4096;
    /// The newest this many are kept.
    public const int EntryLimit = 5000;
    /// Larger files are left alone: a history file that big is not worth the download.
    public const ulong FileLimit = 8 * 1024 * 1024;

    // Parsing

    /// Bash: one command per line. With `HISTTIMEFORMAT` set, a `#1700000000` line before a
    /// command is when it ran.
    public static IReadOnlyList<ShellHistoryLine> ParseBash(ReadOnlySpan<byte> data)
    {
        var result = new List<ShellHistoryLine>();
        DateTimeOffset? pendingDate = null;
        foreach (var line in Lines(data))
        {
            if (line.StartsWith('#') && ParseSeconds(line[1..]) is { } seconds && seconds > 0)
            {
                pendingDate = FromSeconds(seconds);
                continue;
            }
            if (Clean(line) is { } command) result.Add(new ShellHistoryLine(command, pendingDate));
            pendingDate = null;
        }
        return result;
    }

    /// Zsh, plain or with `EXTENDED_HISTORY`: `: 1700000000:0;command`. A line that ends in a
    /// backslash goes on to the next one, which is how zsh keeps a command of several lines.
    /// Zsh writes some bytes "metafied", 0x83 then the byte XOR 0x20, so the raw bytes are
    /// restored before they are read as text.
    public static IReadOnlyList<ShellHistoryLine> ParseZsh(ReadOnlySpan<byte> data)
    {
        var result = new List<ShellHistoryLine>();
        StringBuilder? current = null;
        DateTimeOffset? currentDate = null;

        void Finish()
        {
            if (current is not null && Clean(current.ToString()) is { } command)
                result.Add(new ShellHistoryLine(command, currentDate));
            current = null;
            currentDate = null;
        }

        foreach (var line in Lines(Unmetafy(data)))
        {
            var text = line;
            DateTimeOffset? date = null;
            if (current is null && ExtendedHeader(line) is { } header)
            {
                date = FromSeconds(header.Seconds);
                text = header.Remainder;
            }
            var continues = text.EndsWith('\\') && !text.EndsWith(@"\\", StringComparison.Ordinal);
            if (continues) text = text[..^1];
            if (current is null)
            {
                current = new StringBuilder(text);
                currentDate = date;
            }
            else
            {
                current.Append('\n').Append(text);
            }
            if (!continues) Finish();
        }
        Finish();
        return result;
    }

    /// Fish (`~/.local/share/fish/fish_history`), a YAML-like list:
    /// `- cmd: make test` then `  when: 1700000000`. Fish writes a backslash as `\\` and a
    /// line break inside a command as `\n`. Not on the Mac yet.
    public static IReadOnlyList<ShellHistoryLine> ParseFish(ReadOnlySpan<byte> data)
    {
        var result = new List<ShellHistoryLine>();
        string? command = null;
        DateTimeOffset? date = null;

        void Finish()
        {
            if (command is not null && Clean(command) is { } cleaned) result.Add(new ShellHistoryLine(cleaned, date));
            command = null;
            date = null;
        }

        foreach (var line in Lines(data))
        {
            if (line.StartsWith("- cmd: ", StringComparison.Ordinal))
            {
                Finish();
                command = UnescapeFish(line["- cmd: ".Length..]);
            }
            else if (command is not null && line.StartsWith("  when: ", StringComparison.Ordinal)
                && ParseSeconds(line["  when: ".Length..].Trim()) is { } seconds && seconds > 0)
            {
                date = FromSeconds(seconds);
            }
        }
        Finish();
        return result;
    }

    static string UnescapeFish(string text)
    {
        if (!text.Contains('\\')) return text;
        var output = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] is '\\' or 'n')
            {
                output.Append(text[i + 1] == 'n' ? '\n' : '\\');
                i++;
            }
            else
            {
                output.Append(text[i]);
            }
        }
        return output.ToString();
    }

    /// `: 1700000000:0;rest` → (1700000000, rest).
    static (double Seconds, string Remainder)? ExtendedHeader(string line)
    {
        if (!line.StartsWith(": ", StringComparison.Ordinal)) return null;
        var semicolon = line.IndexOf(';');
        if (semicolon < 0) return null;
        var parts = line[2..semicolon].Split(':');
        if (parts.Length != 2 || ParseSeconds(parts[0]) is not { } seconds
            || !long.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
            return null;
        return (seconds, line[(semicolon + 1)..]);
    }

    static double? ParseSeconds(string text) =>
        double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    static DateTimeOffset? FromSeconds(double seconds)
    {
        try { return DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(seconds * 1000)); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    public static byte[] Unmetafy(ReadOnlySpan<byte> data)
    {
        if (!data.Contains((byte)0x83)) return data.ToArray();
        var output = new List<byte>(data.Length);
        var meta = false;
        foreach (var b in data)
        {
            if (meta)
            {
                output.Add((byte)(b ^ 0x20));
                meta = false;
            }
            else if (b == 0x83) meta = true;
            else output.Add(b);
        }
        return output.ToArray();
    }

    static string[] Lines(ReadOnlySpan<byte> data) =>
        Encoding.UTF8.GetString(data).Replace("\r\n", "\n").Split('\n');

    /// The command as it can go back to a shell, or null. Control characters other than line
    /// breaks and tabs could drive the terminal, and bytes that are not UTF-8 are not a
    /// command typed at a prompt, so such lines are left out.
    public static string? Clean(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0) return null;
        if (trimmed.Length > CommandLimit && TerminalText.CharacterCount(trimmed) > CommandLimit) return null;
        foreach (var rune in trimmed.EnumerateRunes())
        {
            var value = rune.Value;
            if (value is '\n' or '\t') continue;
            if (value < 0x20 || value is >= 0x7F and <= 0x9F || value == 0xFFFD) return null;
        }
        return trimmed;
    }

    // Merging

    /// Every file as one list, newest first, each command once at its newest. A line with a
    /// time sorts by it; one without takes its file's modification time, in file order, so
    /// the newer file's commands come first.
    public static IReadOnlyList<ShellHistoryEntry> Merge(IEnumerable<ShellHistorySource> sources, int limit = EntryLimit)
    {
        var keyed = new List<(double Key, int Order, ShellHistoryLine Line)>();
        var order = 0;
        foreach (var source in sources)
        {
            var baseSeconds = (source.Modified ?? DateTimeOffset.UnixEpoch).ToUnixTimeMilliseconds() / 1000.0;
            var count = source.Lines.Count;
            for (var index = 0; index < count; index++)
            {
                var line = source.Lines[index];
                var key = line.Date is { } date ? date.ToUnixTimeMilliseconds() / 1000.0 : baseSeconds - (count - index) * 0.001;
                keyed.Add((key, order++, line));
            }
        }
        keyed.Sort((a, b) => a.Key != b.Key ? b.Key.CompareTo(a.Key) : b.Order.CompareTo(a.Order));
        var seen = new HashSet<string>();
        var result = new List<ShellHistoryEntry>();
        foreach (var item in keyed)
        {
            if (!seen.Add(item.Line.Command)) continue;
            result.Add(new ShellHistoryEntry(item.Line.Command, item.Line.Date));
            if (result.Count == limit) break;
        }
        return result;
    }

    /// Entries holding every word of the query, case aside.
    public static IReadOnlyList<ShellHistoryEntry> Matching(IReadOnlyList<ShellHistoryEntry> entries, string query)
    {
        var words = TerminalText.Words(query);
        if (words.Length == 0) return entries;
        return entries.Where(entry =>
        {
            var command = entry.Command.ToLowerInvariant();
            return words.All(command.Contains);
        }).ToList();
    }

    // Reading the files

    /// A history file: where it is under the home folder, the name shown, and how to read it.
    public sealed record HistoryFile(string RelativePath, string Name, Func<byte[], IReadOnlyList<ShellHistoryLine>> Parse);

    public static IReadOnlyList<HistoryFile> Files { get; } =
    [
        new(".zsh_history", ".zsh_history", data => ParseZsh(data)),
        new(".bash_history", ".bash_history", data => ParseBash(data)),
        new(".local/share/fish/fish_history", "fish_history", data => ParseFish(data)),
    ];

    /// Reads every history file from the home folder. Each is downloaded to a private folder
    /// in `scratch`, read and deleted at once; a file that is missing, not a file or too big
    /// is skipped.
    public static async Task<ShellHistoryLoaded> LoadAsync(
        IHistoryFileServer server, string scratch, CancellationToken cancellation = default)
    {
        var home = await server.Canonicalize(".");
        var folder = Path.Combine(scratch, $"netkitty-history-{Guid.NewGuid()}");
        CreatePrivateDirectory(folder);
        try
        {
            var sources = new List<ShellHistorySource>();
            var read = new List<string>();
            var skipped = new List<string>();
            foreach (var file in Files)
            {
                cancellation.ThrowIfCancellationRequested();
                var path = home == "/" ? $"/{file.RelativePath}" : $"{home.TrimEnd('/')}/{file.RelativePath}";
                RemoteEntry info;
                try { info = await server.Stat(path); }
                catch (Exception e) when (e is not OperationCanceledException) { continue; }
                if (info.Kind != RemoteEntryKind.File || info.UnsafeName)
                {
                    skipped.Add($"{file.Name} is not a file");
                    continue;
                }
                if (info.Size is { } size && size > FileLimit)
                {
                    skipped.Add($"{file.Name} is over 8 MB");
                    continue;
                }
                var local = Path.Combine(folder, file.RelativePath.Replace('.', '_').Replace('/', '_'));
                try
                {
                    await server.Download(path, local, cancellation);
                    var data = await File.ReadAllBytesAsync(local, cancellation);
                    TryDelete(local);
                    if ((ulong)data.Length > FileLimit)
                    {
                        skipped.Add($"{file.Name} is over 8 MB");
                        continue;
                    }
                    var modified = info.ModifiedSecs is { } secs ? DateTimeOffset.FromUnixTimeSeconds(secs) : (DateTimeOffset?)null;
                    sources.Add(new ShellHistorySource(file.Parse(data), modified));
                    read.Add(file.Name);
                }
                catch (Exception e) when (e is not OperationCanceledException || !cancellation.IsCancellationRequested)
                {
                    TryDelete(local);
                    skipped.Add($"{file.Name} could not be read");
                }
            }
            return new ShellHistoryLoaded(Merge(sources), read, skipped);
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (Exception) { /* the temp folder is cleaned by the OS later */ }
        }
    }

    static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception) { }
    }

    /// A folder only this user can read. On Windows, a folder under the user's profile
    /// already is; elsewhere it gets mode 0700.
    internal static void CreatePrivateDirectory(string path)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}

/// Where a host's history stands.
public abstract record HostHistoryState
{
    public sealed record Loading : HostHistoryState;
    public sealed record Loaded(ShellHistoryLoaded Result) : HostHistoryState;
    public sealed record Failed(string Message) : HostHistoryState;
}

/// What has been read from each host's history files, for as long as NetKitty is unlocked.
/// Loading is on request only: the user presses Load from server, or autocomplete asks
/// once when Settings allow it. Call from the UI thread; `PropertyChanged` reports
/// `States` after each change.
public sealed class HostHistoryCache : ObservableObject
{
    readonly Dictionary<string, HostHistoryState> states = new();
    readonly Dictionary<string, CancellationTokenSource> tasks = new();

    public IReadOnlyDictionary<string, HostHistoryState> States => states;

    public HostHistoryState? State(string hostId) => states.GetValueOrDefault(hostId);

    /// Opens a channel with `open`, reads the files and closes it again. The returned task
    /// ends when the state is set; the UI need not await it.
    public Task Load(string hostId, Func<Task<IHistoryFileServer>> open, string? scratch = null)
    {
        if (states.GetValueOrDefault(hostId) is HostHistoryState.Loading) return Task.CompletedTask;
        Set(hostId, new HostHistoryState.Loading());
        var source = new CancellationTokenSource();
        tasks[hostId] = source;
        return Run(hostId, open, scratch ?? Path.GetTempPath(), source);
    }

    async Task Run(string hostId, Func<Task<IHistoryFileServer>> open, string scratch, CancellationTokenSource source)
    {
        HostHistoryState state;
        try
        {
            var server = await open();
            try
            {
                state = new HostHistoryState.Loaded(await ShellHistory.LoadAsync(server, scratch, source.Token));
            }
            finally
            {
                try { await server.Close(); } catch (Exception) { }
            }
        }
        catch (Exception e)
        {
            state = new HostHistoryState.Failed(e.IsUserChoice() ? "Cancelled." : e.DisplayMessage());
        }
        if (source.IsCancellationRequested) return;
        tasks.Remove(hostId);
        Set(hostId, state);
    }

    void Set(string hostId, HostHistoryState state)
    {
        states[hostId] = state;
        OnPropertyChanged(nameof(States));
    }

    /// Forgets every host's history, as locking does.
    public void Clear()
    {
        foreach (var source in tasks.Values) source.Cancel();
        tasks.Clear();
        states.Clear();
        OnPropertyChanged(nameof(States));
    }
}
