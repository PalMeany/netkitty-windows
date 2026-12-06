using NetKitty.Core.Ffi;
using NetKitty.Logic.Terminal;
using Xunit;

namespace NetKitty.Tests.Terminal;

public class PromptLineTests
{
    [Fact]
    public void CommonPrompts()
    {
        Assert.Equal(new PromptReading("user@web-1:~/src$", "git sta"), PromptLine.Read("user@web-1:~/src$ git sta"));
        Assert.Equal("tail -f sys", PromptLine.Read("root@db:/var/log# tail -f sys")?.Input);
        Assert.Equal("ls", PromptLine.Read("[deploy@edge app]$ ls")?.Input);
        Assert.Equal("brew up", PromptLine.Read("mac% brew up")?.Input);
        Assert.Equal("cargo b", PromptLine.Read("~/src ❯ cargo b")?.Input);
        Assert.Equal("dir", PromptLine.Read("PS C:\\Users\\me> dir")?.Input);
        Assert.Equal("", PromptLine.Read("$ ")?.Input);
    }

    [Fact]
    public void TheFirstTerminatorEndsThePromptSoRedirectsStayInTheCommand()
    {
        var reading = PromptLine.Read("u@h:~$ echo hi > out.txt");
        Assert.Equal("u@h:~$", reading?.Prompt);
        Assert.Equal("echo hi > out.txt", reading?.Input);
    }

    [Fact]
    public void NotAPrompt()
    {
        Assert.Null(PromptLine.Read("[sudo] password for deploy: "));
        Assert.Null(PromptLine.Read("Password: "));
        Assert.Null(PromptLine.Read("Reading package lists... Done"));
        Assert.Null(PromptLine.Read(new string('x', 200) + "$ ls"));
    }

    [Fact]
    public void TheCursorMustBeAtTheEndOfWhatWasTyped()
    {
        Assert.Null(PromptLine.Read("u@h:~$ git ", "status"));
        Assert.NotNull(PromptLine.Read("u@h:~$ git ", "   "));
    }

    [Fact]
    public void FolderFromThePrompt()
    {
        Assert.Equal("~/src", PromptLine.Directory("user@web-1:~/src$"));
        Assert.Equal("/var/log", PromptLine.Directory("root@db:/var/log#"));
        Assert.Equal("/etc/nginx", PromptLine.Directory("user@host /etc/nginx %"));
        Assert.Equal("~", PromptLine.Directory("u@h:~$"));
        Assert.Null(PromptLine.Directory("[deploy@edge app]$"));
        Assert.Null(PromptLine.Directory("mac%"));
    }

    [Fact]
    public void FolderFromOsc7()
    {
        Assert.Equal("/home/deploy/My Docs", PromptLine.DirectoryFromOsc7("file://web-1/home/deploy/My%20Docs"));
        Assert.Equal("/srv", PromptLine.DirectoryFromOsc7("file:///srv"));
        Assert.Equal("/srv", PromptLine.DirectoryFromOsc7("/srv"));
        Assert.Null(PromptLine.DirectoryFromOsc7("http://example.com/x"));
        Assert.Null(PromptLine.DirectoryFromOsc7("file://host"));
    }
}

public class AutocompleteTests
{
    [Fact]
    public void CommandsStartingWithWhatIsTypedSessionFirst()
    {
        var suggestions = Autocomplete.CommandSuggestions(
            "git s",
            session: ["git status", "ls"],
            history: ["git stash pop", "git status", "git show HEAD", "for x in a; do\n echo; done"]);
        Assert.Equal(["git status", "git stash pop", "git show HEAD"], suggestions.Select(s => s.Text));
        Assert.Equal(["tatus", "tash pop", "how HEAD"], suggestions.Select(s => s.Insertion));
        Assert.Equal([SuggestionSource.Session, SuggestionSource.History, SuggestionSource.History], suggestions.Select(s => s.Source));
    }

    [Fact]
    public void SnippetsComeAfterHistory()
    {
        var snippets = Autocomplete.SnippetCommands([
            SnippetTests.Snippet("Logs", "journalctl -fu app\n"),
            SnippetTests.Snippet("Deploy", "git pull\nmake"),
            SnippetTests.Snippet("Status", "git status"),
        ]);
        Assert.Equal(["journalctl -fu app", "git status"], snippets);
        var suggestions = Autocomplete.CommandSuggestions("j", [], ["jobs -l"], snippets);
        Assert.Equal([SuggestionSource.History, SuggestionSource.Snippet], suggestions.Select(s => s.Source));
    }

    [Fact]
    public void NothingForAnEmptyLineOrAnExactMatchAndCaseMatters()
    {
        Assert.Empty(Autocomplete.CommandSuggestions("  ", ["ls"], []));
        Assert.Empty(Autocomplete.CommandSuggestions("ls", ["ls"], []));
        Assert.Empty(Autocomplete.CommandSuggestions("LS", ["ls -la"], []));
    }

    [Fact]
    public void TheLimitHolds()
    {
        var history = Enumerable.Range(0, 20).Select(n => $"echo {n}");
        Assert.Equal(Autocomplete.Limit, Autocomplete.CommandSuggestions("echo", [], history).Count);
    }

    [Fact]
    public void CurrentWord()
    {
        Assert.Equal("ls", Autocomplete.CurrentWord("ls").Word);
        Assert.True(Autocomplete.CurrentWord("ls").IsFirst);
        Assert.Equal("My\\ Do", Autocomplete.CurrentWord("cat My\\ Do").Word);
        Assert.False(Autocomplete.CurrentWord("cat My\\ Do").IsFirst);
        Assert.Equal("", Autocomplete.CurrentWord("ls ").Word);
    }

    [Fact]
    public void PathRequests()
    {
        Assert.Null(Autocomplete.PathRequestFor("ls")); // a command's own name is not a path
        Assert.Null(Autocomplete.PathRequestFor("ls ")); // nothing typed of the name yet
        Assert.Null(Autocomplete.PathRequestFor("echo $HO"));
        Assert.Null(Autocomplete.PathRequestFor("cat \"My"));
        Assert.Null(Autocomplete.PathRequestFor("cat ~"));
        Assert.Equal(new PathRequest("/etc/", "ng", false), Autocomplete.PathRequestFor("cat /etc/ng"));
        Assert.Equal(new PathRequest("", "sr", true), Autocomplete.PathRequestFor("cd sr"));
        Assert.Equal(new PathRequest("./", "scr", false), Autocomplete.PathRequestFor("./scr"));
        Assert.Equal(new PathRequest("~/", ".ss", false), Autocomplete.PathRequestFor("vim ~/.ss"));
    }

    [Fact]
    public void ResolvingTheFolder()
    {
        string? Resolve(string input, string? cwd) =>
            Autocomplete.Resolve(Autocomplete.PathRequestFor(input)!, cwd, "/home/u");
        Assert.Equal("/etc", Resolve("cat /etc/ng", null));
        Assert.Equal("/home/u", Resolve("cat ~/.ss", "/tmp"));
        Assert.Equal("/home/u", Resolve("cat no", null)); // an unknown folder falls back to home
        Assert.Equal("/home/u/src", Resolve("cat no", "~/src"));
        Assert.Equal("/srv/app/lib", Resolve("cat ../lib/x", "/srv/app/bin"));
        Assert.Equal("/home/u/My Docs", Resolve("cat My\\ Docs/a", "/home/u"));
        Assert.Null(Resolve("cat ~bob/x", null));
        Assert.Null(Resolve("cat x", "relative"));
    }

    static readonly PathEntry[] Entries =
    [
        new("src", true), new("scripts", true), new("setup.py", false), new(".secret", false),
        new("sbin\u001B[31m", false), new("My Docs", true), new("readme", false),
    ];

    [Fact]
    public void PathSuggestions()
    {
        var suggestions = Autocomplete.PathSuggestions(Entries, new PathRequest("", "s", false));
        Assert.Equal(["scripts/", "src/", "setup.py"], suggestions.Select(s => s.Text)); // folders first, no hidden, no control codes
        Assert.Equal(["cripts/", "rc/", "etup.py"], suggestions.Select(s => s.Insertion));
        Assert.Equal([SuggestionSource.Folder, SuggestionSource.Folder, SuggestionSource.File], suggestions.Select(s => s.Source));

        var folders = Autocomplete.PathSuggestions(Entries, new PathRequest("", "s", true));
        Assert.Equal(["scripts/", "src/"], folders.Select(s => s.Text));

        var hidden = Autocomplete.PathSuggestions(Entries, new PathRequest("", ".", false));
        Assert.Equal([".secret"], hidden.Select(s => s.Text));

        var spaced = Autocomplete.PathSuggestions(Entries, new PathRequest("", "My\\ D", false));
        Assert.Equal(["ocs/"], spaced.Select(s => s.Insertion));
        var unescaped = Autocomplete.PathSuggestions(Entries, new PathRequest("", "M", false));
        Assert.Equal(["y\\ Docs/"], unescaped.Select(s => s.Insertion));
    }

    [Fact]
    public void Escaping()
    {
        Assert.Equal("a\\ b\\(1\\)\\&.txt", Autocomplete.Escape("a b(1)&.txt"));
        Assert.Equal("ünï-code_1.0", Autocomplete.Escape("ünï-code_1.0"));
        Assert.Equal("a b\\c", Autocomplete.Unescape("a\\ b\\\\c"));
    }

    [Fact]
    public void AiSuggestionsMustGoOnFromWhatWasTyped()
    {
        Assert.Equal(new AutocompleteSuggestion("git status -s", "tatus -s", SuggestionSource.Ai),
            Autocomplete.AiSuggestion("git s", "git status -s\n"));
        Assert.Null(Autocomplete.AiSuggestion("git s", "git s"));
        Assert.Null(Autocomplete.AiSuggestion("git s", "ls -la"));
        Assert.Null(Autocomplete.AiSuggestion("git s", "git status\nrm -rf /"));
        Assert.Null(Autocomplete.AiSuggestion("git s", "git st\u001B[31m"));
    }

    [Fact]
    public void SessionCommandsAreNewestFirstAndClean()
    {
        var commands = new SessionCommands();
        commands.Record("  ls -la ");
        commands.Record("uptime");
        commands.Record("ls -la");
        commands.Record("");
        commands.Record("bad\u001B[0m");
        Assert.Equal(["ls -la", "uptime"], commands.Commands);
        for (var index = 0; index < 300; index++) commands.Record($"echo {index}");
        Assert.Equal(SessionCommands.Limit, commands.Commands.Count);
        Assert.Equal("echo 299", commands.Commands[0]);
    }
}

public class PathListingCacheTests
{
    static RemoteEntry Entry(string name, RemoteEntryKind kind, bool unsafeName = false) =>
        new(name, $"/x/{name}", kind, null, null, null, unsafeName);

    [Fact]
    public async Task ListsOnceWhileFreshAndDropsUnsafeNames()
    {
        var clock = DateTimeOffset.FromUnixTimeSeconds(0);
        var cache = new PathListingCache(TimeSpan.FromSeconds(10), () => clock);
        var calls = 0;
        Task<RemoteEntry[]> List(string _)
        {
            calls++;
            return Task.FromResult<RemoteEntry[]>([
                Entry("a", RemoteEntryKind.Directory), Entry("b", RemoteEntryKind.File), Entry("c/d", RemoteEntryKind.File, true),
            ]);
        }
        var first = await cache.Entries("/x", List);
        Assert.Equal(["a", "b"], first.Select(e => e.Name));
        Assert.Equal([true, false], first.Select(e => e.IsDirectory));
        await cache.Entries("/x", List);
        Assert.Equal(1, calls);
        clock = clock.AddSeconds(11);
        await cache.Entries("/x", List);
        Assert.Equal(2, calls);

        var homes = 0;
        var home = await cache.Home(() => { homes++; return Task.FromResult("/home/u"); });
        await cache.Home(() => { homes++; return Task.FromResult("/elsewhere"); });
        Assert.Equal("/home/u", home);
        Assert.Equal(1, homes);
    }

    [Fact]
    public void SettingsAreOffUntilTurnedOn()
    {
        var store = new MemoryPreferenceStore();
        var settings = new AutocompleteSettings(store);
        Assert.False(settings.Enabled);
        Assert.False(settings.UseAI);
        Assert.True(settings.UseServerHistory);
        settings.Enabled = true;
        settings.UseServerHistory = false;
        var again = new AutocompleteSettings(store);
        Assert.True(again.Enabled);
        Assert.False(again.UseServerHistory);
        Assert.True(store.GetBool(AutocompleteSettings.Keys.Enabled));
    }
}

public class AutocompleteSuggesterTests
{
    [Fact]
    public async Task PathsComeFirstThenCommands()
    {
        var sftp = new ListingServer(new() { ["/home/u/src"] = [("main.rs", false), ("lib", true)] });
        var opened = 0;
        using var suggester = new AutocompleteSuggester(() => { opened++; return Task.FromResult<ISftpSession?>(sftp); });
        suggester.Commands.Record("cat ~/src/old.txt");
        var reading = PromptLine.Read("u@h:~/src$ cat ")!;
        Assert.Equal(["cat ~/src/old.txt"], (await suggester.SuggestAsync(reading, [])).Select(s => s.Text));
        Assert.Empty(sftp.Listed); // no name typed yet, so nothing is listed

        reading = PromptLine.Read("u@h:~/src$ cat m")!;
        var found = await suggester.SuggestAsync(reading, ["cat main.rs | wc -l"]);
        Assert.Equal(["main.rs", "cat main.rs | wc -l"], found.Select(s => s.Text));
        Assert.Equal(["ain.rs", "ain.rs | wc -l"], found.Select(s => s.Insertion));

        suggester.ReportedDirectory = "/home/u/src";
        reading = PromptLine.Read("$ cd l")!;
        Assert.Equal(["lib/"], (await suggester.SuggestAsync(reading, [])).Select(s => s.Text));
        Assert.Equal(1, opened);
        Assert.Equal(["/home/u/src"], sftp.Listed.Distinct());
    }

    [Fact]
    public async Task AFailedListingOpensANewChannelNextTime()
    {
        var sftp = new ListingServer(new()) { Fail = true };
        var opened = 0;
        using var suggester = new AutocompleteSuggester(() => { opened++; return Task.FromResult<ISftpSession?>(sftp); });
        var reading = PromptLine.Read("u@h:/srv$ cat a")!;
        Assert.Empty(await suggester.SuggestAsync(reading, []));
        Assert.Empty(await suggester.SuggestAsync(reading, []));
        Assert.Equal(2, opened);
    }

    [Fact]
    public async Task NoChannelMeansCommandsOnly()
    {
        using var suggester = new AutocompleteSuggester(null);
        var found = await suggester.SuggestAsync(PromptLine.Read("$ cat /etc/h")!, ["cat /etc/hosts"]);
        Assert.Equal(["cat /etc/hosts"], found.Select(s => s.Text));
    }

    [Fact]
    public async Task TheAIAddsOneNewSuggestionWhenAllowed()
    {
        var ai = new FakeAI { Reply = "git status --short" };
        using var suggester = new AutocompleteSuggester(null, ai, aiDelay: TimeSpan.Zero);
        var reading = PromptLine.Read("$ git st")!;
        var suggestion = await suggester.AskAIAsync(reading, [], "linux", CancellationToken.None);
        Assert.Equal("atus --short", suggestion?.Insertion);
        Assert.Equal(("git st", "linux"), ai.Asked);

        var have = new AutocompleteSuggestion("git status --short", "atus --short", SuggestionSource.History);
        Assert.Null(await suggester.AskAIAsync(reading, [have], null, CancellationToken.None));
        Assert.Null(await suggester.AskAIAsync(PromptLine.Read("$ gi")!, [], null, CancellationToken.None));
        ai.IsConfigured = false;
        Assert.Null(await suggester.AskAIAsync(reading, [], null, CancellationToken.None));
    }

    [Fact]
    public async Task TypingOnCancelsTheAIWait()
    {
        var ai = new FakeAI { Reply = "git status" };
        using var suggester = new AutocompleteSuggester(null, ai, aiDelay: TimeSpan.FromSeconds(30));
        using var typed = new CancellationTokenSource();
        var asking = suggester.AskAIAsync(PromptLine.Read("$ git st")!, [], null, typed.Token);
        typed.Cancel();
        Assert.Null(await asking);
        Assert.Null(ai.Asked);
    }

    sealed class FakeAI : IAutocompleteAI
    {
        public bool IsConfigured { get; set; } = true;
        public string? Reply { get; init; }
        public (string, string?)? Asked { get; private set; }

        public Task<string?> CompleteLineAsync(string line, string? os, CancellationToken cancellation)
        {
            Asked = (line, os);
            return Task.FromResult(Reply);
        }
    }
}

/// An SFTP session that only lists folders. Nothing else is needed by autocomplete.
sealed class ListingServer(Dictionary<string, (string Name, bool IsDirectory)[]> folders) : ISftpSession
{
    public bool Fail { get; init; }
    public List<string> Listed { get; } = [];

    public Task<string> Canonicalize(string path) => Task.FromResult("/home/u");

    public Task<RemoteEntry[]> List(string path)
    {
        if (Fail) throw new CoreException.Ssh("channel closed");
        Listed.Add(path);
        var entries = folders.GetValueOrDefault(path) ?? [];
        return Task.FromResult(entries.Select(e => new RemoteEntry(
            e.Name, $"{path}/{e.Name}", e.IsDirectory ? RemoteEntryKind.Directory : RemoteEntryKind.File,
            null, null, null, false)).ToArray());
    }

    public Task Chmod(string path, uint mode) => throw new NotSupportedException();
    public Task Close() => Task.CompletedTask;
    public Task Delete(string path) => throw new NotSupportedException();
    public Task<ulong> Download(string remotePath, string localPath, TransferDelegate? @delegate, CancelHandle? cancel) =>
        throw new NotSupportedException();
    public Task Mkdir(string path) => throw new NotSupportedException();
    public Task Rename(string from, string to) => throw new NotSupportedException();
    public Task<RemoteEntry> Stat(string path) => throw new NotSupportedException();
    public Task<ulong> Upload(string localPath, string remotePath, TransferDelegate? @delegate, CancelHandle? cancel) =>
        throw new NotSupportedException();
}
