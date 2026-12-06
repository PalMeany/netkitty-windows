using System.Text;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Terminal;
using NetKitty.Logic.Vault;
using NetKitty.Logic.Workspace;
using Xunit;

namespace NetKitty.Tests.Terminal;

public class SessionModelTests
{
    static (ConnectionPool Pool, FakeConnector Connector, FakeVault Vault) MakePool()
    {
        var connector = new FakeConnector();
        var vault = new FakeVault();
        vault.HostList.Add(TestData.Host("web-1", "192.0.2.10") with { Id = "h1" });
        var pool = new ConnectionPool
        {
            Connector = connector, Vault = vault, Settings = new TerminalSettings(new MemoryPreferenceStore()),
        };
        return (pool, connector, vault);
    }

    static TerminalSessionModel Pane(ConnectionPool pool, out FakeScreen screen)
    {
        var pane = pool.NewPane("h1", "web-1");
        screen = new FakeScreen();
        pane.Screen.Attach(screen);
        return pane;
    }

    [Fact]
    public void TrustingTheKeyAndAnsweringThePasswordOpensTheShell() => UiLoop.Run(async () =>
    {
        var (pool, connector, _) = MakePool();
        connector.AskKey = FakeConnector.Key();
        connector.AskAuth = FakeConnector.Password();
        var pane = Pane(pool, out var screen);
        var started = pane.Start();

        await UiLoop.Until(() => pane.Connection?.Prompt is ConnectionPrompt.NewHostKey);
        var connection = pane.Connection!;
        Assert.Equal(ConnectionLog.Stage.Verifying, connection.Log.CurrentStage);
        Assert.Contains("SHA256:abc", connection.Log.Entries[^1].Text);
        connection.AnswerHostKey(trust: true);

        await UiLoop.Until(() => connection.Prompt is ConnectionPrompt.Auth);
        Assert.Equal(ConnectionLog.Stage.Authenticating, connection.Log.CurrentStage);
        Assert.Equal("The server asks for a password", connection.Log.Entries[^1].Text);
        connection.AnswerAuth(new AuthPromptResponse.Answers(["hunter2"]));

        await started;
        Assert.IsType<SessionPhase.Running>(pane.Phase);
        Assert.Equal(ConnectionLog.Stage.Done, connection.Log.CurrentStage);
        Assert.DoesNotContain(connection.Log.Entries, e => e.Text.Contains("hunter2"));
        Assert.Contains("The shell is ready", connection.Log.PlainText());
        Assert.Null(connection.Prompt);

        var channel = connector.Links[0].Channels[0];
        Assert.Equal("xterm-256color", channel.Term);
        channel.Output.OnOutput(Encoding.UTF8.GetBytes("hello\r\n"));
        await UiLoop.Until(() => screen.Text == "hello\r\n");

        pane.SendText("ls\r");
        await UiLoop.Until(() => channel.WrittenText == "ls\r");
    });

    [Fact]
    public void NotTrustingTheKeyEndsTheAttempt() => UiLoop.Run(async () =>
    {
        var (pool, connector, _) = MakePool();
        connector.AskKey = FakeConnector.Key();
        var pane = Pane(pool, out _);
        var started = pane.Start();
        await UiLoop.Until(() => pane.Connection?.Prompt is not null);
        pane.Connection!.AnswerHostKey(trust: false);
        await started;
        Assert.Equal("The host key was not trusted.", pane.Failure);
        Assert.True(pane.Connection.Log.Failed);
    });

    [Fact]
    public void CancellingAtThePromptIsNotAFailure() => UiLoop.Run(async () =>
    {
        var (pool, connector, _) = MakePool();
        connector.AskAuth = FakeConnector.Password();
        var pane = Pane(pool, out _);
        var started = pane.Start();
        await UiLoop.Until(() => pane.Connection?.Prompt is ConnectionPrompt.Auth);
        pane.CancelConnecting();
        await started;
        Assert.Equal(new SessionPhase.Ended(null), pane.Phase);
        Assert.IsType<AuthPromptResponse.Cancelled>(connector.LastAnswer);
        Assert.Equal("Cancelled", pane.Connection!.Log.Entries[^1].Text);
        Assert.IsType<ConnectionState.Idle>(pane.Connection.State);
    });

    [Fact]
    public void AFailureShowsItsMessageAndTheJumpHostItHappenedAt() => UiLoop.Run(async () =>
    {
        var (pool, connector, _) = MakePool();
        connector.Fail = new CoreException.JumpHostFailed(0, "bastion", 22, "connection refused");
        var pane = Pane(pool, out _);
        await pane.Start();
        Assert.Equal("Jump host 1 (bastion) failed: connection refused.", pane.Failure);
        Assert.Equal(new ConnectionRoute.Point.Jump(0), pane.Connection!.FailedAt);
    });

    [Fact]
    public void AChangedKeyWaitsForReviewAndCanBeReplaced() => UiLoop.Run(async () =>
    {
        var (pool, connector, _) = MakePool();
        var presented = FakeConnector.Key();
        connector.Fail = new CoreException.HostKeyChanged("192.0.2.10", 22, ["SHA256:old"], presented);
        var pane = Pane(pool, out _);
        await pane.Start();
        Assert.IsType<SessionPhase.Connecting>(pane.Phase);
        var state = Assert.IsType<ConnectionState.Failed>(pane.Connection!.State);
        Assert.IsType<ConnectionProblem.HostKeyChanged>(state.Problem);

        connector.Fail = null;
        PresentedHostKey? replaced = null;
        pane.Connection.ReplaceKeyAndReconnect(key => replaced = key);
        await pane.Start();
        Assert.Same(presented, replaced);
        Assert.IsType<SessionPhase.Running>(pane.Phase);
    });

    [Fact]
    public void TwoPanesOnOneHostShareTheConnection() => UiLoop.Run(async () =>
    {
        var (pool, connector, _) = MakePool();
        var first = Pane(pool, out _);
        var second = Pane(pool, out _);
        await Task.WhenAll(first.Start(), second.Start());
        Assert.Equal(1, connector.Connects);
        Assert.Same(first.Connection, second.Connection);
        Assert.Equal(2, connector.Links[0].Channels.Count);

        first.Close();
        Assert.False(connector.Links[0].Closed);
        Assert.True(pool.Connections.ContainsKey("h1"));
        second.Close();
        await UiLoop.Until(() => connector.Links[0].Closed);
        Assert.Empty(pool.Connections);
    });

    [Fact]
    public void TheStartupSnippetRunsFirstAndBackspaceFollowsTheHost() => UiLoop.Run(async () =>
    {
        var (pool, connector, vault) = MakePool();
        vault.SnippetList.Add(new SnippetRecord("s1", "hello", "cd /srv\nls\n", [], false, ""));
        vault.HostList[0] = vault.HostList[0] with { StartupSnippetId = "s1", Backspace = "ctrl_h" };
        var pane = Pane(pool, out _);
        await pane.Start();
        pane.Send([(byte)'a', 0x7f]);
        var channel = connector.Links[0].Channels[0];
        await UiLoop.Until(() => channel.WrittenBytes.Length == 13);
        Assert.Equal("cd /srv\rls\ra\b", channel.WrittenText);
    });

    [Fact]
    public void AHostCharsetIsDecodedAndEncoded() => UiLoop.Run(async () =>
    {
        var (pool, connector, vault) = MakePool();
        vault.HostList[0] = vault.HostList[0] with { Charset = "KOI8-R" };
        var pane = Pane(pool, out var screen);
        await pane.Start();
        var channel = connector.Links[0].Channels[0];
        channel.Output.OnOutput([0xF0, 0xD2, 0xC9, 0xD7, 0xC5, 0xD4]); // "Привет" in KOI8-R
        await UiLoop.Until(() => screen.Text == "Привет");
        pane.SendText("да");
        await UiLoop.Until(() => channel.WrittenBytes.Length == 2);
        Assert.Equal(new byte[] { 0xC4, 0xC1 }, channel.WrittenBytes);
    });

    [Fact]
    public void AResizeWhileOpeningReachesTheShell() => UiLoop.Run(async () =>
    {
        var (pool, connector, _) = MakePool();
        connector.Gate = new TaskCompletionSource();
        var pane = Pane(pool, out _);
        var started = pane.Start();
        pane.SizeChanged(132, 43);
        connector.Gate.SetResult();
        await started;
        var channel = connector.Links[0].Channels[0];
        await UiLoop.Until(() => channel.Resizes.Contains((132u, 43u)));
    });

    [Fact]
    public void ADroppedConnectionCountsDownAndReconnects() => UiLoop.Run(async () =>
    {
        var (pool, connector, _) = MakePool();
        var clock = DateTimeOffset.Parse("2026-12-06T10:00:00Z");
        var pane = Pane(pool, out var screen);
        pane.Now = () => clock;
        await pane.Start();
        Assert.True(pane.AutoReconnect);

        var link = connector.Links[0];
        link.Closed = true;
        link.Channels[0].Output.OnClosed(null);
        await UiLoop.Until(() => pane.Phase is SessionPhase.Lost);
        Assert.Equal(1, pane.ReconnectSecondsLeft);
        Assert.Equal("The connection dropped. Reconnecting in 1 s…", pane.EndedLine);

        clock = clock.AddSeconds(1);
        await UiLoop.Until(() => pane.IsLive);
        Assert.Equal(2, connector.Connects);
        Assert.IsType<ReconnectSchedule.State.Idle>(pane.ReconnectSchedule.Current);
        Assert.Contains(screen.Texts, t => t.Contains("reconnecting"));
    });

    [Fact]
    public void ADroppedConnectionWithAutoReconnectOffWaitsForTheUser() => UiLoop.Run(async () =>
    {
        var (pool, connector, _) = MakePool();
        pool.Settings.AutoReconnect = false;
        var pane = Pane(pool, out _);
        await pane.Start();
        connector.Links[0].Closed = true;
        connector.Links[0].Channels[0].Output.OnClosed(null);
        await UiLoop.Until(() => pane.Phase is SessionPhase.Lost);
        Assert.Null(pane.ReconnectSecondsLeft);
        Assert.Equal("The connection dropped.", pane.EndedLine);
        pane.Reconnect();
        await UiLoop.Until(() => pane.IsLive);
    });

    [Fact]
    public void AShellThatExitsSaysWithWhatStatus() => UiLoop.Run(async () =>
    {
        var (pool, connector, _) = MakePool();
        var pane = Pane(pool, out var screen);
        await pane.Start();
        var channel = connector.Links[0].Channels[0];
        channel.Output.OnOutput(Encoding.UTF8.GetBytes("logout\r\n"));
        channel.Output.OnClosed(0);
        await UiLoop.Until(() => pane.Phase is SessionPhase.Ended);
        Assert.Equal("logout\r\n", screen.Text); // output first, then the close
        Assert.Equal("The session ended with status 0.", pane.EndedLine);
    });

    [Fact]
    public void AMoshHostSaysItIsNotAvailableOnWindows() => UiLoop.Run(async () =>
    {
        var (pool, connector, vault) = MakePool();
        vault.HostList[0] = vault.HostList[0] with { Protocol = "mosh" };
        var pane = Pane(pool, out _);
        await pane.Start();
        Assert.Equal(MoshOnWindows.Unavailable, pane.Failure);
        Assert.Equal(0, connector.Connects);

        vault.HostList[0] = vault.HostList[0] with { Protocol = "quic" };
        await pane.Start();
        Assert.Contains("quic", pane.Failure);
    });

    [Fact]
    public void OutputBeforeTheViewIsKeptForIt() => UiLoop.Run(async () =>
    {
        var (pool, connector, _) = MakePool();
        var pane = pool.NewPane("h1", "web-1");
        await pane.Start();
        connector.Links[0].Channels[0].Output.OnOutput(Encoding.UTF8.GetBytes("banner"));
        await Task.Delay(20);
        var screen = new FakeScreen();
        pane.Screen.Attach(screen);
        Assert.Equal("banner", screen.Text);

        // A view made again draws the same.
        var again = new FakeScreen();
        pane.Screen.Attach(again);
        Assert.Equal("banner", again.Text);
        connector.Links[0].Channels[0].Output.OnOutput(Encoding.UTF8.GetBytes("!"));
        await UiLoop.Until(() => again.Text == "banner!");
        Assert.Equal("banner", screen.Text);
    });

    [Fact]
    public void JumpHostPromptsSayWhoAsks() => UiLoop.Run(async () =>
    {
        var (pool, connector, vault) = MakePool();
        vault.IdentityList.Add(new IdentityRecord("i1", "ops", "ops", null, null, false, ""));
        vault.HostList.Add(TestData.Host("bastion", "192.0.2.1") with { Id = "j1", IdentityId = "i1" });
        vault.HostList[0] = vault.HostList[0] with { JumpHostIds = ["j1"] };
        connector.AskKey = FakeConnector.Key(jump: 0);
        var pane = Pane(pool, out _);
        var started = pane.Start();
        await UiLoop.Until(() => pane.Connection?.Prompt is not null);
        Assert.Equal("Jump host 1 · bastion is not known yet. Its key is SHA256:abc", pane.Connection!.Log.Entries[^1].Text);
        Assert.Equal("Destination · web-1", pane.Connection.AskerName(null));
        pane.Connection.AnswerHostKey(true);
        await started;
    });

    [Fact]
    public void EachAttemptIsInTheLogsSection() => UiLoop.Run(async () =>
    {
        var (pool, connector, _) = MakePool();
        var history = new ConnectionHistory(null);
        pool.History = new ConnectionHistoryAttempts(history);
        var pane = Pane(pool, out _);
        await pane.Start();
        var record = Assert.Single(history.Records);
        Assert.Equal("web-1", record.HostLabel);
        Assert.Equal(ConnectionOutcome.Connected, record.Outcome);
        Assert.Contains(ConnectionChannel.Shell, record.Channels);
        pane.Close();
        await UiLoop.Until(() => history.Records[0].Outcome == ConnectionOutcome.Disconnected);

        connector.Fail = new CoreException.Network("timed out");
        await Pool2(pool).Start();
        Assert.Equal(ConnectionOutcome.Failed, history.Records[0].Outcome);
        static TerminalSessionModel Pool2(ConnectionPool pool) => pool.NewPane("h1", "web-1");
    });

    [Fact]
    public void RecordingKeepsOutputFromItsStartOnly() => UiLoop.Run(async () =>
    {
        var dir = Directory.CreateTempSubdirectory("nk-rec-").FullName;
        try
        {
            var (pool, connector, _) = MakePool();
            var pane = Pane(pool, out var screen);
            await pane.Start();
            var channel = connector.Links[0].Channels[0];
            channel.Output.OnOutput(Encoding.UTF8.GetBytes("before\r\n"));
            await UiLoop.Until(() => screen.Text.Length > 0);
            var recorder = new SessionRecorder(dir, "web-1", plainText: true);
            pane.StartRecording(recorder);
            channel.Output.OnOutput(Encoding.UTF8.GetBytes("\u001b[1mafter\u001b[0m\r\n"));
            await UiLoop.Until(() => screen.Text.Contains("after"));
            pane.StopRecording();
            await recorder.WhenWritten();
            await UiLoop.Until(() => pane.RecordingFile is not null);
            Assert.False(pane.IsRecording);
            Assert.Equal("after\n", File.ReadAllText(pane.RecordingFile!));
        }
        finally { Directory.Delete(dir, true); }
    });

    // ---- Tabs ----

    [Fact]
    public void ASplitTabNamesItsPanesAndBroadcastsToThem() => UiLoop.Run(async () =>
    {
        var (pool, connector, _) = MakePool();
        var tab = pool.Open("h1", "web-1");
        var first = tab.Focused;
        await first.Start();
        Assert.Equal("web-1", tab.Title);

        var second = tab.SplitFocused(SplitAxis.Horizontal)!;
        await UiLoop.Until(() => second.IsLive);
        Assert.Equal("web-1 +1", tab.Title);
        Assert.Same(second, tab.Focused);
        Assert.Equal([first, second], tab.Panes);

        tab.InputText("a", first.Id);
        tab.Broadcast = true;
        tab.InputText("b", second.Id);
        var channels = connector.Links[0].Channels;
        await UiLoop.Until(() => channels[0].WrittenText == "ab" && channels[1].WrittenText == "b");

        Assert.True(tab.Remove(second.Id));
        Assert.False(tab.Broadcast);
        Assert.False(tab.Remove(first.Id), "the last pane closes the tab instead");
        Assert.Equal("web-1", tab.SuggestedWorkspaceName);
        Assert.Equal(new WorkspacePane("h1"), tab.WorkspaceTree().Leaves[0]);
    });

    [Fact]
    public void ATabTakesAnotherTabsPanes()
    {
        var (pool, _, _) = MakePool();
        var left = pool.Open("h1", "web-1");
        var right = pool.Open("h1", "web-1");
        Assert.True(left.Accepts(right));
        Assert.True(left.Absorb(right, left.Focused.Id, PaneDirection.Right));
        Assert.Equal(2, left.Panes.Count);
        Assert.Empty(right.Panes);
        Assert.False(left.Accepts(left));
    }

    // ---- Pieces ----

    [Fact]
    public void TheLogKeepsTheNewestEntriesAndOnlyMovesForward()
    {
        var now = DateTimeOffset.Parse("2026-12-06T10:00:00Z");
        var log = ConnectionLog.Begin("192.0.2.10", now).AuthPrompt("a password", null, now);
        log = log.NewHostKey("SHA256:x", null, now);
        Assert.Equal(ConnectionLog.Stage.Authenticating, log.CurrentStage);
        for (var i = 0; i < 300; i++) log = log.Core(new ConnectionLogEntry(ConnectionLogLevel.Info, $"line {i}"), now);
        Assert.Equal(ConnectionLog.Limit, log.Entries.Count);
        Assert.Equal("line 299", log.Entries[^1].Text);
        log = log.Core(new ConnectionLogEntry(ConnectionLogLevel.Warning, "env\u001b[31m refused\n"), now);
        Assert.Equal(["env[31m refused"], log.Warnings);
        Assert.Equal("10:00:00 ! env[31m refused", log.PlainText(TimeZoneInfo.Utc).Split('\n')[^1]);
    }

    [Fact]
    public void ReconnectsBackOffThenGiveUp()
    {
        var now = DateTimeOffset.Parse("2026-12-06T10:00:00Z");
        var schedule = new ReconnectSchedule(maxAttempts: 3);
        schedule.Dropped(now);
        Assert.Equal(1, schedule.SecondsLeft(now));
        Assert.False(schedule.BeginIfDue(now));
        Assert.True(schedule.BeginIfDue(now.AddSeconds(1)));
        schedule.AttemptFailed(now.AddSeconds(1));
        Assert.Equal(2, schedule.SecondsLeft(now.AddSeconds(1)));
        Assert.True(schedule.BeginNow());
        schedule.AttemptFailed(now);
        Assert.Equal(new ReconnectSchedule.State.Waiting(3, now.AddSeconds(5)), schedule.Current);
        Assert.True(schedule.BeginNow());
        schedule.AttemptFailed(now);
        Assert.Equal(new ReconnectSchedule.State.GaveUp(3), schedule.Current);
        Assert.Equal(TimeSpan.FromSeconds(30), ReconnectSchedule.Delay(9));
    }

    [Fact]
    public void ADropSoonAfterAReconnectIsTheSameOutage()
    {
        var now = DateTimeOffset.Parse("2026-12-06T10:00:00Z");
        var schedule = new ReconnectSchedule();
        schedule.Dropped(now);
        schedule.BeginNow();
        schedule.Succeeded(now);
        schedule.Dropped(now.AddSeconds(5));
        Assert.Equal(2, schedule.Attempt);
        schedule.Cancel();
        schedule.Dropped(now.AddSeconds(5));
        Assert.Equal(1, schedule.Attempt);
    }

    [Fact]
    public void TheOutputQueueBlocksWhenFullAndSplitsChunks()
    {
        var queue = new TerminalOutputQueue(capacity: 10);
        Assert.True(queue.Push(new byte[8]));
        var pushed = Task.Run(() => queue.Push(new byte[8]));
        Assert.False(pushed.Wait(100), "a full queue holds the core thread");
        Assert.Equal(5, queue.Pop(5).Length);
        Assert.True(pushed.Wait(1000) || queue.Pop(3).Length == 3);
        Assert.True(pushed.Wait(1000));
        Assert.True(queue.PeakBytes <= 16);
        queue.Close();
        Assert.False(queue.Push(new byte[1]));
        Assert.True(new TerminalOutputQueue(4).Push(new byte[100]), "one big chunk still goes through");
    }

    [Fact]
    public void ThePumpWaitsForTheScreenAndClosesAfterTheOutput() => UiLoop.Run(async () =>
    {
        var fed = new List<byte>();
        uint? closedWith = 99;
        var accepts = true;
        var pump = new TerminalOutputPump(b => { fed.AddRange(b); accepts = false; }, s => closedWith = s, () => accepts);
        await Task.Run(() =>
        {
            pump.OnOutput(new byte[100_000]);
            pump.OnOutput(new byte[100_000]);
            pump.OnClosed(7);
        });
        await UiLoop.Until(() => fed.Count == TerminalOutputPump.SliceBytes);
        await Task.Delay(30);
        Assert.Equal(TerminalOutputPump.SliceBytes, fed.Count);
        Assert.Equal(99u, closedWith);
        while (fed.Count < 200_000)
        {
            accepts = true;
            pump.Wake();
            await Task.Delay(1);
        }
        await UiLoop.Until(() => closedWith == 7);
    });

    [Fact]
    public void RoutesAreDirectOrThroughTheFirstHopsProxy()
    {
        var vault = new FakeVault();
        vault.IdentityList.Add(new IdentityRecord("i1", "ops", "ops", null, null, false, ""));
        vault.GroupList.Add(new GroupRecord("g1", "prod", null, "i1", false, ""));
        var proxy = new HostProxyRecord("socks5", "127.0.0.1", 1080, null, null, "");
        vault.HostList.Add(TestData.Host("a", "192.0.2.1") with { Id = "a", GroupId = "g1", Proxy = proxy });
        vault.HostList.Add(TestData.Host("b", "192.0.2.2") with { Id = "b", JumpHostIds = ["a"] });
        vault.HostList.Add(TestData.Host("lonely", "192.0.2.3") with { Id = "c" });

        var route = vault.Route(["b"], "dest", null);
        Assert.Equal(["a", "b"], route.Hops.Select(h => h.HostId));
        Assert.Same(proxy, route.Proxy);
        Assert.Equal("Jump host “b” has no username. Give it credentials first.", route.Problem);
        Assert.Equal("Jump host 2 · b", route.Name(1, "dest"));

        Assert.Contains("loops", vault.Route(["a", "a"], null, null).Problem);
        Assert.Equal("Jump host 1 no longer exists.", vault.Route(["gone"], null, null).Problem);
        Assert.True(vault.Route([], null, null).IsDirect);
    }

    [Fact]
    public void QuickConnectsGetAnIdAndALabel()
    {
        var (pool, _, _) = MakePool();
        var id = pool.RegisterDirect(new DirectConnection("192.0.2.5", 2222, "root", null, null, null, null), "root@192.0.2.5");
        Assert.StartsWith(ConnectionPool.DirectPrefix, id);
        Assert.Equal("root@192.0.2.5", pool.DirectLabel(id));
        Assert.IsType<SessionRoute.Ssh>(pool.Route(id));
        var connection = pool.Acquire(id, Guid.NewGuid())!;
        Assert.Equal("192.0.2.5:2222", connection.Target);
        Assert.Null(pool.DirectLabel("h1"));
    }

}
