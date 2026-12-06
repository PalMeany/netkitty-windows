using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

// Session logs: what a server sends to a terminal, written to a file on this PC.
//
// Only output is written. Keystrokes never are, so a password typed at a prompt that does
// not echo stays out of the file. Whatever the server echoes back, such as the commands
// typed at a shell prompt, is output and is in the file.

/// Turns a terminal output stream into plain text: escape sequences go, line endings become
/// `\n`, and backspaces and carriage returns edit the line as a terminal would show it, more
/// or less. It keeps its state between chunks, so a sequence split across two reads is still
/// removed.
public sealed class AnsiStripper
{
    enum State
    {
        Text,
        /// After ESC.
        Escape,
        /// ESC followed by an intermediate byte, as in `ESC ( B`: one more byte ends it.
        EscapeIntermediate,
        /// ESC [ … final byte.
        Csi,
        /// OSC, DCS, SOS, PM or APC: a string up to BEL or ESC \.
        String,
        /// ESC inside a string, which may begin ST.
        StringEscape,
    }

    /// A line longer than this is written out in pieces.
    public const int LineLimit = 64 * 1024;

    State state = State.Text;
    readonly List<byte> line = [];
    bool pendingReturn;

    /// The text that is complete after these bytes: whole lines, each ending in `\n`.
    public byte[] Feed(ReadOnlySpan<byte> bytes)
    {
        var output = new List<byte>();
        foreach (var b in bytes)
        {
            switch (state)
            {
                case State.Text:
                    Text(b, output);
                    break;
                case State.Escape:
                    state = b switch
                    {
                        0x5B => State.Csi, // [
                        0x5D or 0x50 or 0x58 or 0x5E or 0x5F => State.String, // ] P X ^ _
                        >= 0x20 and <= 0x2F => State.EscapeIntermediate,
                        0x1B => State.Escape,
                        _ => State.Text,
                    };
                    break;
                case State.EscapeIntermediate:
                    if (b is not (>= 0x20 and <= 0x2F)) state = State.Text;
                    break;
                case State.Csi:
                    if (b is >= 0x40 and <= 0x7E) state = State.Text;
                    else if (b == 0x1B) state = State.Escape;
                    else if (b is 0x18 or 0x1A) state = State.Text;
                    break;
                case State.String:
                    if (b == 0x07) state = State.Text;
                    else if (b == 0x1B) state = State.StringEscape;
                    else if (b is 0x18 or 0x1A) state = State.Text;
                    break;
                case State.StringEscape:
                    state = b == 0x5C ? State.Text : b == 0x1B ? State.StringEscape : State.String;
                    break;
            }
        }
        return output.ToArray();
    }

    /// The line being written, without ending it: what the cursor's line shows so far.
    public byte[] Pending() => line.ToArray();

    /// What is left of the last line, at the end of the session.
    public byte[] Finish()
    {
        pendingReturn = false;
        if (line.Count == 0) return [];
        var rest = line.Append((byte)0x0A).ToArray();
        line.Clear();
        return rest;
    }

    void Text(byte b, List<byte> output)
    {
        if (pendingReturn)
        {
            pendingReturn = false;
            // A return on its own goes back to the start of the line, and what follows
            // writes over it: a progress bar, or a prompt drawn again.
            if (b != 0x0A) line.Clear();
        }
        switch (b)
        {
            case 0x1B:
                state = State.Escape;
                break;
            case 0x0A:
                output.AddRange(line);
                output.Add(0x0A);
                line.Clear();
                break;
            case 0x0D:
                pendingReturn = true;
                break;
            case 0x08:
                RemoveLastCharacter();
                break;
            case 0x09:
                line.Add(b);
                break;
            case <= 0x1F or 0x7F:
                break;
            default:
                line.Add(b);
                if (line.Count >= LineLimit)
                {
                    output.AddRange(line);
                    line.Clear();
                }
                break;
        }
    }

    /// Backspace moves back one character: the last UTF-8 sequence, not one byte of it.
    void RemoveLastCharacter()
    {
        while (line.Count > 0)
        {
            var last = line[^1];
            line.RemoveAt(line.Count - 1);
            if ((last & 0xC0) != 0x80) return;
        }
    }
}

/// Where logs go and what they are called.
public static class SessionLogFiles
{
    /// The default folder, inside NetKitty's own data folder: `<data>/Session Logs`.
    public static string DefaultFolder(string dataDirectory) => Path.Combine(dataDirectory, "Session Logs");

    static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// A host's name as a folder name: no slashes, colons or other characters Windows
    /// refuses, no control characters, not hidden, not a device name such as `COM3` (a
    /// serial host is often called that), and not too long.
    public static string FolderName(string label)
    {
        var builder = new StringBuilder(label.Length);
        foreach (var rune in label.EnumerateRunes())
        {
            var value = rune.Value;
            if (value is '/' or ':' or '\\' or '<' or '>' or '"' or '|' or '?' or '*') builder.Append('-');
            else if (value < 0x20 || value is >= 0x7F and <= 0x9F) builder.Append(' ');
            else builder.Append(rune.ToString());
        }
        var name = TerminalText.TrimSpaces(builder.ToString()).TrimStart('.');
        if (TerminalText.CharacterCount(name) > 80) name = TerminalText.PrefixCharacters(name, 80);
        // Windows drops dots and spaces at the end of a name, so they are dropped here.
        name = name.TrimEnd('.', ' ');
        if (name.Length == 0) return "Host";
        var stem = name.Split('.')[0].TrimEnd(' ');
        return ReservedNames.Contains(stem) ? name + "_" : name;
    }

    /// `2026-12-06 14-03-22.log`, in this PC's time zone unless told otherwise.
    public static string FileName(DateTimeOffset startedAt, TimeZoneInfo? timeZone = null)
    {
        var local = TimeZoneInfo.ConvertTime(startedAt, timeZone ?? TimeZoneInfo.Local);
        return local.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture) + ".log";
    }

    /// A file in `folder` that does not exist yet: the name, or the name with a number.
    public static string FreePath(string folder, string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var path = Path.Combine(folder, name);
        for (var number = 2; File.Exists(path); number++) path = Path.Combine(folder, $"{stem} {number}.log");
        return path;
    }
}

/// Writes one session's output to a file, on a worker of its own so that the terminal never
/// waits for the disk. The file is made with the first output, so a session that never
/// connects leaves nothing behind. Folders and the file are private to this user (on
/// Windows, by living under the user's profile; elsewhere, by mode 0700 and 0600).
///
/// `OnOpened` and `OnFailed` are told once, on the synchronization context the recorder
/// was made on (the UI thread in the app), or on the worker when there is none.
public sealed class SessionRecorder
{
    public string HostLabel { get; }
    public bool PlainText { get; }
    readonly string folder;
    readonly DateTimeOffset startedAt;
    readonly SynchronizationContext? context;
    readonly object gate = new();
    Task tail = Task.CompletedTask;
    // Touched on the worker only.
    FileStream? stream;
    readonly AnsiStripper stripper = new();
    bool failed;
    bool stopped;
    volatile string? filePath;

    /// The path of the file made, once it has been.
    public event Action<string>? OnOpened;
    /// Why the log could not be made or written.
    public event Action<string>? OnFailed;

    /// `folder` is the logs folder; each host has a folder in it.
    public SessionRecorder(string folder, string hostLabel, bool plainText, DateTimeOffset? startedAt = null)
    {
        this.folder = folder;
        HostLabel = hostLabel;
        PlainText = plainText;
        this.startedAt = startedAt ?? DateTimeOffset.Now;
        context = SynchronizationContext.Current;
    }

    /// The file, once it has been made.
    public string? FilePath => filePath;

    /// Takes a copy of the bytes; they are written later, in order.
    public void Append(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return;
        var copy = bytes.ToArray();
        Enqueue(() =>
        {
            if (stopped || failed) return;
            Write(PlainText ? stripper.Feed(copy) : copy);
        });
    }

    /// Writes what is left and closes the file. Nothing is written after this. The task
    /// ends when the file is closed.
    public Task Stop()
    {
        Enqueue(() =>
        {
            if (stopped) return;
            // What is still held for its line, a prompt say, goes in too, making the file if
            // nothing else has.
            if (PlainText && !failed) Write(stripper.Finish());
            stopped = true;
            Close();
        });
        return WhenWritten();
    }

    /// Ends when every write so far is done.
    public Task WhenWritten()
    {
        lock (gate) return tail;
    }

    void Enqueue(Action work)
    {
        lock (gate)
        {
            tail = tail.ContinueWith(_ => work(), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    void Write(byte[] data)
    {
        if (data.Length == 0) return;
        if (stream is null && !Open()) return;
        try
        {
            stream!.Write(data);
            stream.Flush();
        }
        catch (Exception e)
        {
            Fail($"NetKitty could not write the session log: {e.Message}");
        }
    }

    bool Open()
    {
        var hostFolder = Path.Combine(folder, SessionLogFiles.FolderName(HostLabel));
        try
        {
            ShellHistory.CreatePrivateDirectory(hostFolder);
        }
        catch (Exception e)
        {
            Fail($"NetKitty could not make the session log folder: {e.Message}");
            return false;
        }
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        // Another session on the same host may take the same name at the same moment: the
        // loser takes the next number.
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var file = SessionLogFiles.FreePath(hostFolder, SessionLogFiles.FileName(startedAt));
            try
            {
                stream = new FileStream(file, options);
                filePath = file;
                Tell(OnOpened, file);
                return true;
            }
            catch (IOException) when (File.Exists(file)) { }
            catch (Exception) { break; }
        }
        Fail($"NetKitty could not make a log file in {hostFolder}.");
        return false;
    }

    void Fail(string message)
    {
        failed = true;
        Close();
        Tell(OnFailed, message);
    }

    void Close()
    {
        try { stream?.Dispose(); } catch (Exception) { }
        stream = null;
    }

    void Tell(Action<string>? handler, string value)
    {
        if (handler is null) return;
        if (context is null) handler(value);
        else context.Post(_ => handler(value), null);
    }
}

/// Settings → Terminal → Session logs. Kept on this PC, never synced. Call from the UI
/// thread.
public sealed partial class SessionLogSettings : ObservableObject
{
    public static class Keys
    {
        public const string ByDefault = "sessionLogByDefault";
        public const string PlainText = "sessionLogPlainText";
        public const string Folder = "sessionLogFolder";
    }

    readonly IPreferenceStore store;

    /// Every host's output goes to a file, unless the host says otherwise.
    [ObservableProperty] private bool logByDefault;
    /// Colours and control codes are taken out, so the file reads as plain text.
    [ObservableProperty] private bool plainText;
    /// A folder the user picked, or empty for the default.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Folder))]
    private string folderPath;

    /// `<data>/Session Logs`.
    public string DefaultFolder { get; }

    public SessionLogSettings(IPreferenceStore store, string dataDirectory)
    {
        this.store = store;
        DefaultFolder = SessionLogFiles.DefaultFolder(dataDirectory);
        logByDefault = store.GetBool(Keys.ByDefault) ?? false;
        plainText = store.GetBool(Keys.PlainText) ?? true;
        folderPath = store.GetString(Keys.Folder) ?? "";
    }

    partial void OnLogByDefaultChanged(bool value) => store.Set(Keys.ByDefault, value);
    partial void OnPlainTextChanged(bool value) => store.Set(Keys.PlainText, value);
    partial void OnFolderPathChanged(string value) => store.Set(Keys.Folder, value);

    /// Where logs go now.
    public string Folder => FolderPath.Length == 0 ? DefaultFolder : FolderPath;

    /// Whether a new session on this host starts recording. A host's own choice wins; a local
    /// terminal only records when asked.
    public bool RecordsAtStart(HostRecord? host, bool isLocal)
    {
        if (isLocal) return false;
        return host?.SessionLogging() ?? LogByDefault;
    }

    public SessionRecorder MakeRecorder(string hostLabel, DateTimeOffset? startedAt = null) =>
        new(Folder, hostLabel, PlainText, startedAt);
}

/// A host's own choice about session logs, kept in its `ExtraJson`.
public static class HostSessionLogExtensions
{
    public const string SessionLogKey = "netkittySessionLog";

    /// On, off, or null to follow Settings.
    public static bool? SessionLogging(this HostRecord host) =>
        TerminalExtraFields.String(SessionLogKey, host.ExtraJson) switch
        {
            "on" => true,
            "off" => false,
            _ => null,
        };

    public static HostRecord WithSessionLogging(this HostRecord host, bool? logging) =>
        host with
        {
            ExtraJson = TerminalExtraFields.Setting(
                SessionLogKey, logging is { } on ? (on ? "on" : "off") : null, host.ExtraJson),
        };
}
