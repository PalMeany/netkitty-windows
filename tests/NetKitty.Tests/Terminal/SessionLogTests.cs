using System.Text;
using NetKitty.Logic.Terminal;
using Xunit;

namespace NetKitty.Tests.Terminal;

public class AnsiStripperTests
{
    static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    static string Strip(string[] chunks, bool finish = true)
    {
        var stripper = new AnsiStripper();
        var output = new List<byte>();
        foreach (var chunk in chunks) output.AddRange(stripper.Feed(Utf8(chunk)));
        if (finish) output.AddRange(stripper.Finish());
        return Encoding.UTF8.GetString(output.ToArray());
    }

    [Fact]
    public void ColorsAndCursorMovesGo()
    {
        Assert.Equal("ok done\n", Strip(["\u001B[1;32mok\u001B[0m done\r\n"]));
        Assert.Equal("ab\n", Strip(["a\u001B[2K\u001B[10;4Hb\n"]));
        Assert.Equal("plain\n", Strip(["\u001B(Bplain\u001B=\u001B>\n"]));
    }

    [Fact]
    public void TitlesAndOtherStringsGoWithEitherEnding()
    {
        Assert.Equal("$ ls\n", Strip(["\u001B]0;user@host: ~\u0007$ ls\n"]));
        Assert.Equal("$ pwd\n", Strip(["\u001B]7;file://host/tmp\u001B\\$ pwd\n"]));
        Assert.Equal("x\n", Strip(["\u001BP+q544e\u001B\\x\n"]));
    }

    [Fact]
    public void ASequenceSplitAcrossReadsStillGoes()
    {
        Assert.Equal("red: R\n", Strip(["red: \u001B[3", "1mR\u001B", "[0m\n"]));
        Assert.Equal("x\n", Strip(["\u001B]0;ti", "tle\u0007x\n"]));
    }

    [Fact]
    public void BackspaceAndReturnEditTheLine()
    {
        // Echoed typing with a correction, as a shell redraws it.
        Assert.Equal("ls -l\n", Strip(["lss\b \b\bs -l\r\n"]));
        // A progress bar redrawn on the same line keeps its last state.
        Assert.Equal("100%\n", Strip(["10%\r50%\r100%\n"]));
        // Backspace removes a whole character, not one byte of it.
        Assert.Equal("ab\n", Strip(["añ\bb\n"]));
    }

    [Fact]
    public void OnlyWholeLinesComeOutUntilTheEnd()
    {
        var stripper = new AnsiStripper();
        Assert.Equal(Utf8("one\n"), stripper.Feed(Utf8("one\ntw")));
        Assert.Empty(stripper.Feed(Utf8("o")));
        Assert.Equal(Utf8("two\n"), stripper.Finish());
        Assert.Empty(stripper.Finish());
    }

    [Fact]
    public void OtherControlCharactersGoAndTabsStay()
    {
        Assert.Equal("a\tbc\n", Strip(["a\u0007\tb\u0000c\u007F\n"]));
    }
}

public class SessionLogFilesTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("nk-logs-").FullName;
    public void Dispose() => Directory.Delete(folder, true);

    [Fact]
    public void FolderNamesAreSafe()
    {
        Assert.Equal("web-1", SessionLogFiles.FolderName("web-1"));
        Assert.Equal("root@10.0.0.1-22", SessionLogFiles.FolderName("root@10.0.0.1:22"));
        Assert.Equal("-..-etc", SessionLogFiles.FolderName("../../etc"));
        Assert.Equal("hidden", SessionLogFiles.FolderName(".hidden"));
        Assert.Equal("Host", SessionLogFiles.FolderName("  "));
        Assert.Equal("a b c", SessionLogFiles.FolderName("a\u001Bb\nc"));
        Assert.Equal(80, SessionLogFiles.FolderName(new string('x', 200)).Length);
    }

    [Fact]
    public void FolderNamesAreSafeOnWindowsToo()
    {
        Assert.Equal("a-b-c-d-e-f", SessionLogFiles.FolderName("a<b>c|d?e*f"));
        Assert.Equal("C--x", SessionLogFiles.FolderName("C:\\x"));
        Assert.Equal("router", SessionLogFiles.FolderName("router. . "));
        // A serial host is often named after its port, which Windows keeps for the device.
        Assert.Equal("COM3_", SessionLogFiles.FolderName("COM3"));
        Assert.Equal("nul.txt_", SessionLogFiles.FolderName("nul.txt"));
        Assert.Equal("COM10", SessionLogFiles.FolderName("COM10"));
    }

    [Fact]
    public void FileNamesSortByDate()
    {
        var date = DateTimeOffset.FromUnixTimeSeconds(1_765_000_000);
        Assert.Equal("2025-12-06 05-46-40.log", SessionLogFiles.FileName(date, TimeZoneInfo.Utc));
    }

    [Fact]
    public void ANameThatIsTakenGetsANumber()
    {
        Assert.Equal("a.log", Path.GetFileName(SessionLogFiles.FreePath(folder, "a.log")));
        File.WriteAllBytes(Path.Combine(folder, "a.log"), []);
        Assert.Equal("a 2.log", Path.GetFileName(SessionLogFiles.FreePath(folder, "a.log")));
    }
}

public class SessionRecorderTests : IDisposable
{
    readonly string folder = Path.Combine(Directory.CreateTempSubdirectory("nk-logs-").FullName, "Session Logs");
    public void Dispose() => Directory.Delete(Path.GetDirectoryName(folder)!, true);

    static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    static async Task<string> Contents(SessionRecorder recorder)
    {
        await recorder.WhenWritten();
        Assert.NotNull(recorder.FilePath);
        // Shared read, as the recorder may still hold the file open for writing.
        using var stream = new FileStream(recorder.FilePath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    [Fact]
    public async Task NothingIsMadeUntilThereIsOutput()
    {
        var recorder = new SessionRecorder(folder, "web-1", plainText: false);
        await recorder.Stop();
        Assert.Null(recorder.FilePath);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task RawKeepsEveryByteInAPrivateFile()
    {
        var start = DateTimeOffset.FromUnixTimeSeconds(1_765_000_000);
        var recorder = new SessionRecorder(folder, "web/1", plainText: false, startedAt: start);
        string? opened = null;
        recorder.OnOpened += path => opened = path;
        recorder.Append(Utf8("\u001B[32mok\u001B[0m\r\n"));
        recorder.Append(Utf8("tail"));
        var stopped = recorder.Stop();
        recorder.Append(Utf8("after stop"));
        await stopped;
        Assert.Equal("\u001B[32mok\u001B[0m\r\ntail", await Contents(recorder));
        var path = recorder.FilePath!;
        Assert.Equal(path, opened);
        Assert.Equal("web-1", Path.GetFileName(Path.GetDirectoryName(path)));
        Assert.Equal(SessionLogFiles.FileName(start), Path.GetFileName(path));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(Path.GetDirectoryName(path)!));
        }
    }

    [Fact]
    public async Task PlainTextStripsAndWritesTheLastLineAtStop()
    {
        var recorder = new SessionRecorder(folder, "db", plainText: true);
        recorder.Append(Utf8("\u001B[1mbold\u001B[0m\r\n$ "));
        Assert.Equal("bold\n", await Contents(recorder));
        await recorder.Stop();
        Assert.Equal("bold\n$ \n", await Contents(recorder));
    }

    /// Found live on the Mac: a recording of only a redrawn prompt, with no line end, left no file.
    [Fact]
    public async Task PlainTextWithOnlyAPromptStillMakesAFileAtStop()
    {
        var recorder = new SessionRecorder(folder, "db", plainText: true);
        recorder.Append(Utf8("\u001B[H\u001B[2Juser@host ~ % "));
        await recorder.WhenWritten();
        Assert.Null(recorder.FilePath);
        await recorder.Stop();
        Assert.Equal("user@host ~ % \n", await Contents(recorder));
    }

    [Fact]
    public async Task TwoSessionsStartedTogetherGetTwoFiles()
    {
        var start = DateTimeOffset.Now;
        var a = new SessionRecorder(folder, "h", plainText: false, startedAt: start);
        var b = new SessionRecorder(folder, "h", plainText: false, startedAt: start);
        a.Append([0x61]);
        b.Append([0x62]);
        Assert.Equal("a", await Contents(a));
        Assert.Equal("b", await Contents(b));
        Assert.NotEqual(a.FilePath, b.FilePath);
        await Task.WhenAll(a.Stop(), b.Stop());
    }

    [Fact]
    public async Task AFailureSaysWhyAndWritesNothingMore()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
        File.WriteAllBytes(folder, []); // the logs "folder" is a file
        var recorder = new SessionRecorder(folder, "h", plainText: false);
        var failures = new List<string>();
        recorder.OnFailed += failures.Add;
        recorder.Append(Utf8("x"));
        recorder.Append(Utf8("y"));
        await recorder.Stop();
        // The callback is posted to the test's own context, which may run it a moment later.
        for (var i = 0; i < 200 && failures.Count == 0; i++) await Task.Delay(10);
        Assert.Single(failures);
        Assert.StartsWith("NetKitty could not make the session log folder", failures[0]);
        Assert.Null(recorder.FilePath);
    }

    [Fact]
    public async Task CallbacksArriveOnTheContextTheRecorderWasMadeOn()
    {
        var context = new QueueContext();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        SessionRecorder recorder;
        try { recorder = new SessionRecorder(folder, "h", plainText: false); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        string? opened = null;
        recorder.OnOpened += path => opened = path;
        recorder.Append(Utf8("x"));
        await recorder.Stop();
        Assert.Null(opened);
        context.RunAll();
        Assert.Equal(recorder.FilePath, opened);
    }

    sealed class QueueContext : SynchronizationContext
    {
        readonly List<(SendOrPostCallback, object?)> queue = [];
        public override void Post(SendOrPostCallback d, object? state) { lock (queue) queue.Add((d, state)); }
        public void RunAll()
        {
            List<(SendOrPostCallback, object?)> items;
            lock (queue) { items = queue.ToList(); queue.Clear(); }
            foreach (var (d, state) in items) d(state);
        }
    }
}

public class SessionLogSettingsTests
{
    [Fact]
    public void DefaultsAndTheHostsOwnChoice()
    {
        var data = Path.Combine(Path.GetTempPath(), "nk-data");
        var settings = new SessionLogSettings(new MemoryPreferenceStore(), data);
        Assert.False(settings.LogByDefault);
        Assert.True(settings.PlainText);
        Assert.Equal(Path.Combine(data, "Session Logs"), settings.Folder);
        var changed = new List<string?>();
        settings.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        settings.FolderPath = Path.Combine(Path.GetTempPath(), "elsewhere");
        Assert.Equal(Path.Combine(Path.GetTempPath(), "elsewhere"), settings.Folder);
        Assert.Contains(nameof(SessionLogSettings.Folder), changed);

        var host = TestData.Host("web", "192.0.2.1");
        Assert.Null(host.SessionLogging());
        Assert.False(settings.RecordsAtStart(host, isLocal: false));
        settings.LogByDefault = true;
        Assert.True(settings.RecordsAtStart(host, isLocal: false));
        Assert.False(settings.RecordsAtStart(null, isLocal: true)); // a local shell records only when asked
        host = host.WithSessionLogging(false);
        Assert.False(settings.RecordsAtStart(host, isLocal: false));
        settings.LogByDefault = false;
        host = host.WithSessionLogging(true);
        Assert.True(settings.RecordsAtStart(host, isLocal: false));
        Assert.Contains("netkittySessionLog", host.ExtraJson);
        host = host.WithSessionLogging(null);
        Assert.Null(host.SessionLogging());
    }

    [Fact]
    public void SettingsAreKept()
    {
        var store = new MemoryPreferenceStore();
        var data = Path.Combine(Path.GetTempPath(), "nk-data");
        var settings = new SessionLogSettings(store, data) { LogByDefault = true, PlainText = false, FolderPath = "D:\\Logs" };
        var again = new SessionLogSettings(store, data);
        Assert.True(again.LogByDefault);
        Assert.False(again.PlainText);
        Assert.Equal("D:\\Logs", again.FolderPath);
        Assert.Equal(settings.MakeRecorder("h").PlainText, again.MakeRecorder("h").PlainText);
    }
}
