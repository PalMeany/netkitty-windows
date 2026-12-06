using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

// Command autocomplete, without AI by default: while a command is typed at a shell prompt,
// suggest how it goes on, from what this session ran, from the host's own shell history,
// from snippets, and from the files in the folder the current word points at.
//
// What is typed is read back from the screen, not from the keys: a password typed at a
// prompt that does not echo never reaches the screen, so it is never seen here. A suggestion
// only ever adds characters after the cursor, and only when the user accepts it.

/// The prompt on the cursor's line, up to and with its last character, such as
/// `user@host:~/src$`, and what has been typed after it, up to the cursor.
public sealed record PromptReading(string Prompt, string Input);

/// The shell prompt on the cursor's line, and the command typed after it.
public static class PromptLine
{
    /// How common prompts end. The first one on the line is taken as the prompt's end.
    public static readonly IReadOnlyList<string> Terminators = ["$ ", "# ", "% ", "> ", "❯ ", "➜ ", "λ ", "» "];
    /// A longer prompt is more likely output than a prompt.
    public const int PromptLimit = 160;

    /// The prompt and command on the cursor's line: `beforeCursor` is the line up to the
    /// cursor, `afterCursor` the rest of it. Null when the line doesn't look like a prompt,
    /// or when the cursor is not at the end of what was typed.
    public static PromptReading? Read(string beforeCursor, string afterCursor = "")
    {
        if (TerminalText.TrimSpaces(afterCursor).Length != 0) return null;
        int bestStart = -1, bestEnd = -1;
        foreach (var terminator in Terminators)
        {
            var at = beforeCursor.IndexOf(terminator, StringComparison.Ordinal);
            if (at >= 0 && (bestStart < 0 || at < bestStart))
            {
                bestStart = at;
                bestEnd = at + terminator.Length;
            }
        }
        if (bestStart < 0) return null;
        var prompt = beforeCursor[..(bestEnd - 1)];
        if (TerminalText.CharacterCount(prompt) > PromptLimit) return null;
        var input = beforeCursor[bestEnd..];
        if (input.Any(c => c < 0x20)) return null;
        return new PromptReading(prompt, input);
    }

    /// The folder the prompt shows, when it shows a path: `user@host:~/src$` gives `~/src`,
    /// `user@host /var/log %` gives `/var/log`. A bare folder name, as in `[user@host src]$`,
    /// can't be found from here, so it gives null.
    public static string? Directory(string prompt)
    {
        var tokens = prompt.Split([' ', ':', '[', ']', '(', ')', '@'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var token in tokens.Reverse())
        {
            var candidate = token;
            while (candidate.Length > 1 && "$#%>❯➜λ»".Contains(candidate[^1])) candidate = candidate[..^1];
            if (candidate == "~" || candidate.StartsWith("~/", StringComparison.Ordinal) || candidate.StartsWith('/'))
                return candidate;
        }
        return null;
    }

    /// The path from an OSC 7 report, `file://host/path`, which a shell sends when its
    /// folder changes.
    public static string? DirectoryFromOsc7(string report)
    {
        const string scheme = "file://";
        if (report.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
        {
            var rest = report[scheme.Length..];
            var slash = rest.IndexOf('/');
            if (slash < 0) return null;
            var path = rest[slash..];
            var end = path.IndexOfAny(['?', '#']);
            if (end >= 0) path = path[..end];
            try { path = Uri.UnescapeDataString(path); } catch (Exception) { return null; }
            return path.Length == 0 ? null : path;
        }
        return report.StartsWith('/') && !report.Contains("://", StringComparison.Ordinal) ? report : null;
    }
}

/// Where a suggestion comes from; the row's icon follows it.
public enum SuggestionSource
{
    /// Run earlier in this session.
    Session,
    /// From the host's shell history files.
    History,
    /// A snippet's one-line script. Windows only so far.
    Snippet,
    /// A file in the folder typed.
    File,
    /// A folder in the folder typed.
    Folder,
    /// Suggested by the AI model in Settings.
    Ai,
}

/// One way to go on. `Text` is what the row shows: the whole command, or the file's name.
/// `Insertion` is what accepting it types: only what comes after the cursor.
public sealed record AutocompleteSuggestion(string Text, string Insertion, SuggestionSource Source)
{
    public string Id => $"{Source}|{Text}";
}

/// A file or folder name to complete.
/// <param name="Directory">The folder to list, as typed: empty for the current folder, `~/x/`, `/etc/`, `src/`.</param>
/// <param name="TypedName">The start of the name, as typed, with any escapes.</param>
/// <param name="FoldersOnly">Folders only, as after `cd`.</param>
public sealed record PathRequest(string Directory, string TypedName, bool FoldersOnly);

/// One name in a listed folder.
public readonly record struct PathEntry(string Name, bool IsDirectory);

public static class Autocomplete
{
    public const int Limit = 6;

    // Commands

    /// Commands that start with what is typed: the session's own first, then the host's
    /// history, then snippets, newest first, each once. A command of several lines is left
    /// out: accepting it would run its first line.
    public static IReadOnlyList<AutocompleteSuggestion> CommandSuggestions(
        string input, IEnumerable<string> session, IEnumerable<string> history,
        IEnumerable<string>? snippets = null, int limit = Limit)
    {
        if (TerminalText.TrimSpaces(input).Length == 0) return [];
        var seen = new HashSet<string>();
        var result = new List<AutocompleteSuggestion>();
        foreach (var (commands, source) in new[]
                 {
                     (session, SuggestionSource.Session), (history, SuggestionSource.History),
                     (snippets ?? [], SuggestionSource.Snippet),
                 })
        {
            foreach (var command in commands)
            {
                if (result.Count >= limit) break;
                if (command.Length <= input.Length || !command.StartsWith(input, StringComparison.Ordinal)
                    || command.Contains('\n') || !seen.Add(command))
                    continue;
                result.Add(new AutocompleteSuggestion(command, command[input.Length..], source));
            }
        }
        return result;
    }

    /// Snippets as commands to suggest: each one-line script, without its line break.
    public static IReadOnlyList<string> SnippetCommands(IEnumerable<SnippetRecord> snippets) =>
        snippets.Select(s => s.Script.Replace("\r\n", "\n").TrimEnd('\n'))
            .Where(script => script.Length > 0 && !script.Contains('\n') && ShellHistory.Clean(script) == script)
            .ToList();

    // Paths

    /// The word the cursor is in: everything after the last space that is not escaped.
    public static (string Word, bool IsFirst) CurrentWord(string input)
    {
        var start = 0;
        var escaped = false;
        for (var index = 0; index < input.Length; index++)
        {
            var character = input[index];
            if (escaped) escaped = false;
            else if (character == '\\') escaped = true;
            else if (character == ' ') start = index + 1;
        }
        var before = TerminalText.TrimSpaces(input[..start]);
        return (input[start..], before.Length == 0);
    }

    /// Commands whose arguments are folders.
    public static readonly IReadOnlySet<string> FolderCommands = new HashSet<string> { "cd", "pushd", "rmdir" };

    /// A file or folder name is worth suggesting when the word is an argument, or looks like
    /// a path itself. The command's own name is not.
    public static PathRequest? PathRequestFor(string input)
    {
        var (word, isFirst) = CurrentWord(input);
        if (word.Length == 0) return null;
        // Quotes and variables are the shell's to expand.
        if (word.IndexOfAny(['"', '\'', '$', '`', '*', '?', '{']) >= 0) return null;
        if (isFirst && !word.Contains('/')) return null;
        var command = input.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        string directory, typedName;
        var slash = word.LastIndexOf('/');
        if (slash >= 0)
        {
            directory = word[..(slash + 1)];
            typedName = word[(slash + 1)..];
        }
        else if (word == "~")
        {
            return null;
        }
        else
        {
            directory = "";
            typedName = word;
        }
        return new PathRequest(directory, typedName, FolderCommands.Contains(command));
    }

    /// The folder to list on the server for a request. `cwd` is where the shell is, if known,
    /// and may start with `~`; `home` is the home folder. Null when it can't be told.
    public static string? Resolve(PathRequest request, string? cwd, string home)
    {
        string Expand(string path)
        {
            if (path == "~") return home;
            if (path.StartsWith("~/", StringComparison.Ordinal)) return Join(home, path[2..]);
            return path;
        }
        var typed = Unescape(request.Directory);
        if (typed.StartsWith('/')) return Normalize(typed);
        if (typed.StartsWith('~'))
        {
            // `~user/` is another user's home, which is not known here.
            if (typed != "~" && !typed.StartsWith("~/", StringComparison.Ordinal)) return null;
            return Normalize(Expand(typed));
        }
        var baseFolder = Expand(cwd ?? "~");
        if (!baseFolder.StartsWith('/')) return null;
        return Normalize(typed.Length == 0 ? baseFolder : Join(baseFolder, typed));
    }

    /// A server path joined as the server reads it, always with `/`.
    static string Join(string directory, string name) =>
        directory.EndsWith('/') ? directory + name : directory + "/" + name;

    /// `/a/./b/../c/` → `/a/c`.
    public static string Normalize(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(part);
        }
        return "/" + string.Join("/", parts);
    }

    /// Names in the folder that start with what was typed. Hidden ones only when the name
    /// typed starts with a dot. A folder's suggestion ends in a slash. Folders come first.
    public static IReadOnlyList<AutocompleteSuggestion> PathSuggestions(
        IEnumerable<PathEntry> entries, PathRequest request, int limit = Limit)
    {
        var typed = Unescape(request.TypedName);
        var showHidden = typed.StartsWith('.');
        var matches = entries
            .Where(entry => entry.Name != "." && entry.Name != ".."
                && entry.Name.StartsWith(typed, StringComparison.Ordinal) && entry.Name != typed
                && (showHidden || !entry.Name.StartsWith('.'))
                && (!request.FoldersOnly || entry.IsDirectory)
                && !entry.Name.Any(c => c < 0x20 || c == 0x7F))
            .ToList();
        matches.Sort((a, b) => a.IsDirectory != b.IsDirectory
            ? (a.IsDirectory ? -1 : 1)
            : TerminalText.StandardCompare(a.Name, b.Name));
        var result = new List<AutocompleteSuggestion>();
        foreach (var entry in matches)
        {
            if (result.Count >= limit) break;
            var full = Escape(entry.Name) + (entry.IsDirectory ? "/" : "");
            if (!full.StartsWith(request.TypedName, StringComparison.Ordinal)) continue;
            result.Add(new AutocompleteSuggestion(
                entry.Name + (entry.IsDirectory ? "/" : ""), full[request.TypedName.Length..],
                entry.IsDirectory ? SuggestionSource.Folder : SuggestionSource.File));
        }
        return result;
    }

    const string Plain = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789._-+@%,:=/";

    /// A name as the shell reads it: spaces and other special characters get a backslash.
    public static string Escape(string name)
    {
        var output = new StringBuilder(name.Length);
        foreach (var character in name)
        {
            if (character < 0x80 && !Plain.Contains(character)) output.Append('\\');
            output.Append(character);
        }
        return output.ToString();
    }

    public static string Unescape(string text)
    {
        var output = new StringBuilder(text.Length);
        var escaped = false;
        foreach (var character in text)
        {
            if (!escaped && character == '\\')
            {
                escaped = true;
                continue;
            }
            escaped = false;
            output.Append(character);
        }
        return output.ToString();
    }

    // AI

    /// A model's completion of `input` as a suggestion, if it really goes on from what was
    /// typed: one line, no control characters, and longer. `line` is the reply already
    /// cleaned of code fences and prompts by the AI client (`AIPrompts.cleanCommand` on the
    /// Mac).
    public static AutocompleteSuggestion? AiSuggestion(string input, string line)
    {
        line = line.Trim();
        if (line.Contains('\n') || line.Length <= input.Length || !line.StartsWith(input, StringComparison.Ordinal)
            || ShellHistory.Clean(line) is null)
            return null;
        return new AutocompleteSuggestion(line, line[input.Length..], SuggestionSource.Ai);
    }
}

/// The seam to the AI assistant (Settings → AI), which another part of the app provides.
/// It gets the line typed so far and the host's system, nothing else.
public interface IAutocompleteAI
{
    /// Whether Settings → AI has an endpoint and model to ask.
    bool IsConfigured { get; }

    /// The whole command line the model would type, cleaned of code fences and prompts, or
    /// null when it has nothing or fails. Never throws for a failed request.
    Task<string?> CompleteLineAsync(string line, string? os, CancellationToken cancellation);
}

/// The commands this session ran, read off the screen when Return was pressed at a prompt.
/// In memory only, and gone with the tab.
public sealed class SessionCommands
{
    public const int Limit = 200;
    readonly List<string> commands = [];

    /// Newest first.
    public IReadOnlyList<string> Commands => commands;

    /// Running a command again moves it to the top.
    public void Record(string input)
    {
        var command = TerminalText.TrimSpaces(input);
        if (command.Length == 0 || ShellHistory.Clean(command) != command) return;
        commands.Remove(command);
        commands.Insert(0, command);
        if (commands.Count > Limit) commands.RemoveAt(commands.Count - 1);
    }
}

/// Lists folders for path suggestions, a little at a time: each folder is read once and kept
/// for a short while, so typing a name does not list the folder at every key. Call from one
/// thread (the UI thread).
public sealed class PathListingCache(TimeSpan? ttl = null, Func<DateTimeOffset>? now = null)
{
    readonly TimeSpan ttl = ttl ?? TimeSpan.FromSeconds(15);
    readonly Func<DateTimeOffset> now = now ?? (() => DateTimeOffset.Now);
    readonly Dictionary<string, (IReadOnlyList<PathEntry> Entries, DateTimeOffset At)> listings = new();
    string? home;

    /// The home folder, asked once.
    public async Task<string> Home(Func<Task<string>> resolve)
    {
        if (home is not null) return home;
        var resolved = await resolve();
        home = resolved;
        return resolved;
    }

    public async Task<IReadOnlyList<PathEntry>> Entries(string path, Func<string, Task<RemoteEntry[]>> list)
    {
        if (listings.TryGetValue(path, out var cached) && now() - cached.At < ttl) return cached.Entries;
        var entries = (await list(path))
            .Where(e => !e.UnsafeName)
            .Take(5000)
            .Select(e => new PathEntry(e.Name, e.Kind == RemoteEntryKind.Directory))
            .ToList();
        listings[path] = (entries, now());
        if (listings.Count > 64) listings.Clear();
        return entries;
    }

    public void Clear()
    {
        listings.Clear();
        home = null;
    }
}

/// What the Mac's autocomplete popover does short of drawing: gathers suggestions for one
/// terminal pane from its sources, and asks the AI after a pause. One per pane; call from
/// the UI thread. The pane feeds `Commands` when Return is pressed at a prompt and sets
/// `ReportedDirectory` from OSC 7.
public sealed class AutocompleteSuggester(
    Func<Task<ISftpSession?>>? openSftp,
    IAutocompleteAI? ai = null,
    PathListingCache? listings = null,
    TimeSpan? aiDelay = null) : IDisposable
{
    readonly PathListingCache listings = listings ?? new PathListingCache();
    readonly TimeSpan aiDelay = aiDelay ?? TimeSpan.FromMilliseconds(700);
    ISftpSession? sftp;
    Task<ISftpSession?>? opening;

    public SessionCommands Commands { get; } = new();

    /// The folder the shell last reported with OSC 7.
    public string? ReportedDirectory { get; set; }

    /// Commands from this session, the host's history and snippets, with names from the
    /// folder typed in front when the word is a path. `history` is the host's loaded shell
    /// history (empty for a local terminal or when Settings say no).
    public async Task<IReadOnlyList<AutocompleteSuggestion>> SuggestAsync(
        PromptReading reading, IEnumerable<string> history, IEnumerable<string>? snippets = null)
    {
        var found = Autocomplete.CommandSuggestions(reading.Input, Commands.Commands, history, snippets);
        if (Autocomplete.PathRequestFor(reading.Input) is { } request)
        {
            var paths = await PathSuggestionsAsync(request, reading.Prompt);
            found = paths.Concat(found).Take(Autocomplete.Limit).ToList();
        }
        return found;
    }

    async Task<IReadOnlyList<AutocompleteSuggestion>> PathSuggestionsAsync(PathRequest request, string prompt)
    {
        if (await OpenSftp() is not { } channel) return [];
        try
        {
            var home = await listings.Home(() => channel.Canonicalize("."));
            var cwd = ReportedDirectory ?? PromptLine.Directory(prompt);
            if (Autocomplete.Resolve(request, cwd, home) is not { } folder) return [];
            var entries = await listings.Entries(folder, channel.List);
            return Autocomplete.PathSuggestions(entries, request);
        }
        catch (Exception)
        {
            // The channel may have gone with a reconnect: open a new one next time.
            Drop();
            listings.Clear();
            return [];
        }
    }

    async Task<ISftpSession?> OpenSftp()
    {
        if (sftp is not null) return sftp;
        if (opening is not null) return await opening;
        if (openSftp is null) return null;
        opening = OpenQuietly(openSftp);
        var opened = await opening;
        opening = null;
        sftp = opened;
        return opened;
    }

    static async Task<ISftpSession?> OpenQuietly(Func<Task<ISftpSession?>> open)
    {
        try { return await open(); } catch (Exception) { return null; }
    }

    /// After a pause, the AI model may add one suggestion, when Settings allow it. Null when
    /// it has none, repeats one in `found`, or `cancellation` fires first (a key was typed).
    public async Task<AutocompleteSuggestion?> AskAIAsync(
        PromptReading reading, IReadOnlyList<AutocompleteSuggestion> found, string? os,
        CancellationToken cancellation)
    {
        if (ai is null || !ai.IsConfigured || reading.Input.Length < 3) return null;
        try
        {
            if (aiDelay > TimeSpan.Zero) await Task.Delay(aiDelay, cancellation);
            var line = await ai.CompleteLineAsync(reading.Input, os, cancellation);
            if (cancellation.IsCancellationRequested || line is null) return null;
            var suggestion = Autocomplete.AiSuggestion(reading.Input, line);
            return suggestion is null || found.Any(s => s.Text == suggestion.Text) ? null : suggestion;
        }
        catch (OperationCanceledException) { return null; }
    }

    void Drop()
    {
        (sftp as IDisposable)?.Dispose();
        sftp = null;
    }

    /// Lets the SFTP channel go, with the pane.
    public void Dispose()
    {
        Drop();
        listings.Clear();
    }
}

/// Settings → Terminal → Autocomplete. Off until turned on.
public sealed partial class AutocompleteSettings : ObservableObject
{
    public static class Keys
    {
        public const string Enabled = "autocompleteEnabled";
        public const string ServerHistory = "autocompleteServerHistory";
        public const string AI = "autocompleteAI";
    }

    readonly IPreferenceStore store;

    [ObservableProperty] private bool enabled;
    /// Reads the host's shell history files once, over SFTP, for suggestions.
    [ObservableProperty] private bool useServerHistory;
    /// Asks the AI model in Settings → AI for a suggestion too, after a pause in typing.
    [ObservableProperty] private bool useAI;

    public AutocompleteSettings(IPreferenceStore store)
    {
        this.store = store;
        enabled = store.GetBool(Keys.Enabled) ?? false;
        useServerHistory = store.GetBool(Keys.ServerHistory) ?? true;
        useAI = store.GetBool(Keys.AI) ?? false;
    }

    partial void OnEnabledChanged(bool value) => store.Set(Keys.Enabled, value);
    partial void OnUseServerHistoryChanged(bool value) => store.Set(Keys.ServerHistory, value);
    partial void OnUseAIChanged(bool value) => store.Set(Keys.AI, value);
}
