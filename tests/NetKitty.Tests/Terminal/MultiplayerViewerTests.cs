using NetKitty.Core.Ffi;
using NetKitty.Logic.Terminal;
using Xunit;
using static NetKitty.Tests.Terminal.Multiplayer;

namespace NetKitty.Tests.Terminal;

public class MultiplayerViewerTests
{
    const string Link = "https://sync.example/terminal-share#s.j.k";
    readonly FakeMultiplayerBackend fake = new();
    readonly RecordingScreen screen = new();

    MultiplayerViewer Joined(MultiplayerTarget? target = null)
    {
        var viewer = new MultiplayerViewer(target ?? new MultiplayerTarget.Link(Link), fake, Inline);
        Assert.Null(viewer.Start(screen));
        Assert.True(viewer.IsJoined);
        return viewer;
    }

    [Fact]
    public void AViewerWatchesAndCannotTypeUntilLet()
    {
        var viewer = Joined();
        Assert.Contains("Joining the shared session…", screen.Text);
        var d = fake.Delegate!;
        d.OnReady("p1", false);
        d.OnOutput("hello"u8.ToArray());
        Assert.Contains("hello", screen.Text);
        Assert.Contains("you can’t type", screen.Text);
        Assert.Equal("p1", viewer.ParticipantId);

        viewer.Write("ls"u8.ToArray());
        Assert.Empty(fake.Session.Input);

        d.OnPresence([Participant("owner", owner: true), Participant("p1", canType: true)]);
        Assert.True(viewer.CanType);
        Assert.Contains("The owner let you type.", screen.Text);
        viewer.Write("ls"u8.ToArray());
        Assert.Equal(["ls"u8.ToArray()], fake.Session.Input);

        d.OnPresence([Participant("p1", canType: false)]);
        Assert.False(viewer.CanType);
        Assert.Contains("The owner turned off your typing.", screen.Text);
    }

    [Fact]
    public void TheOwnersSizeReachesTheView()
    {
        Joined();
        fake.Delegate!.OnResize(132, 50);
        Assert.Equal((132, 50), screen.Size);
        Assert.Empty(fake.Session.Sizes); // a viewer never resizes the owner's terminal
    }

    [Fact]
    public void TheEndIsShownAndEndsTheTab()
    {
        var viewer = Joined();
        var finished = false;
        viewer.OnFinished = () => finished = true;
        fake.Delegate!.OnEnded("the owner left\u001b]0;pwned\u0007");
        Assert.Equal("The shared session ended: the owner left]0;pwned.", screen.EndedMessage);
        Assert.Contains("the owner left", screen.Text);
        Assert.False(screen.Text.Contains('\u0007')); // ordinal: culture compare ignores BEL
        Assert.Equal(screen.EndedMessage, viewer.EndedMessage);
        Assert.True(finished);
        Assert.True(fake.Session.Disposed);
        viewer.Write([1]);
        Assert.Empty(fake.Session.Input);

        var quiet = new FakeMultiplayerBackend();
        var other = new RecordingScreen();
        var second = new MultiplayerViewer(new MultiplayerTarget.Link(Link), quiet, Inline);
        second.Start(other);
        quiet.Delegate!.OnEnded("");
        Assert.Equal("The shared session ended.", other.EndedMessage);
    }

    [Fact]
    public void ClosingTheTabLeavesTheSession()
    {
        var viewer = Joined();
        viewer.Terminate();
        Assert.True(fake.Session.Stopped);
        Assert.True(fake.Session.Disposed);
        Assert.False(viewer.IsJoined);
        Assert.Null(screen.EndedMessage); // the tab is already going
    }

    [Fact]
    public async Task ClosedWhileJoiningLeavesTheSessionItGets()
    {
        fake.Gate = new TaskCompletionSource();
        var viewer = new MultiplayerViewer(new MultiplayerTarget.Link(Link), fake, Inline);
        Assert.Null(viewer.Start(screen));
        Assert.False(viewer.IsJoined);
        viewer.Terminate();
        fake.Gate.SetResult();
        await Task.Yield();
        Assert.True(fake.Session.Stopped);
        Assert.False(viewer.IsJoined);
    }

    [Fact]
    public void ALockEndsTheViewersTabAndSaysWhy()
    {
        var center = new MultiplayerCenter(Inline) { Backend = fake };
        var viewer = center.MakeViewer(new MultiplayerTarget.Link(Link));
        viewer.Start(screen);
        Assert.True(viewer.IsJoined);
        center.StopAll("NetKitty was locked.");
        Assert.NotNull(screen.EndedMessage);
        Assert.True(fake.Session.Stopped);
        Assert.Contains("NetKitty was locked.", screen.Text);
        Assert.Equal(0, center.ViewerCount);
    }

    [Fact]
    public void AWrongLinkOrAFailedJoinSaysWhy()
    {
        var wrong = new MultiplayerViewer(new MultiplayerTarget.Link("https://sync.example/team-invite#a.b.c"), fake, Inline);
        Assert.NotNull(wrong.Start(screen));
        Assert.Empty(fake.Calls);

        fake.Error = new CoreException.NotSignedIn();
        var viewer = new MultiplayerViewer(new MultiplayerTarget.Link(Link), fake, Inline);
        viewer.Start(screen);
        Assert.Contains("Could not join: You are not signed in.", screen.Text);
        Assert.Equal("Could not join: You are not signed in.", screen.EndedMessage);

        fake.Error = new CoreException.Server(501, "nope", "", null);
        var other = new RecordingScreen();
        new MultiplayerViewer(new MultiplayerTarget.Offered("s1"), fake, Inline).Start(other);
        Assert.Equal($"Could not join: {MultiplayerText.SessionsUnsupported}", other.EndedMessage);
    }

    [Fact]
    public async Task OfferedSharesAreJoinedByIdAndListedWhenTheOwnerIsOnline()
    {
        fake.Offered =
        [
            new OfferedTerminalShare("mine", "me", true, true, true, ""),
            new OfferedTerminalShare("away", "o", false, false, false, ""),
            new OfferedTerminalShare("live", "o", false, true, true, ""),
        ];
        var center = new MultiplayerCenter(Inline) { Backend = fake };
        var offered = await center.OfferedShares();
        Assert.Equal(["live"], offered.Select(s => s.Id));
        var viewer = center.MakeViewer(new MultiplayerTarget.Offered("live"));
        Assert.Null(viewer.Start(screen));
        Assert.True(viewer.IsJoined);
        Assert.Equal("joinShare live", fake.Calls[^1]);
    }

    [Fact]
    public void LinksAreRecognisedByShapeAndNeverPrinted()
    {
        Assert.True(MultiplayerText.IsTerminalShareLink(" https://sync.example/terminal-share#s.j.k "));
        Assert.False(MultiplayerText.IsTerminalShareLink("https://sync.example/terminal-share#"));
        Assert.False(MultiplayerText.IsTerminalShareLink("https://sync.example/terminal-share"));
        Assert.False(MultiplayerText.IsTerminalShareLink("https://sync.example/team-invite#a"));
        Assert.DoesNotContain("s.j.k", new MultiplayerTarget.Link(Link).ToString());
    }
}

public class MultiplayerCenterTests
{
    readonly FakeMultiplayerBackend fake = new();

    [Fact]
    public async Task TheCenterKeepsOneSharePerPaneAndEndsThemAll()
    {
        var center = new MultiplayerCenter(Inline) { Backend = fake };
        var changes = 0;
        center.PropertyChanged += (_, e) => changes += e.PropertyName == nameof(MultiplayerCenter.Shares) ? 1 : 0;
        var pane = Guid.NewGuid();
        var share = center.MakeShare(pane, "a");
        Assert.Same(share, center.MakeShare(pane, "a"));
        center.Discard(share);
        Assert.Null(center.ShareFor(pane));

        var first = center.MakeShare(pane, "a");
        await first.Start(fake, new ShareSettings());
        first.Stop();
        Assert.Same(first, center.ShareFor(pane)); // an ended share stays to say why
        center.Forget(pane);
        Assert.Null(center.ShareFor(pane));
        var live = center.MakeShare(pane, "a");
        await live.Start(fake, new ShareSettings());
        Assert.True(center.IsSharing([Guid.NewGuid(), pane]));
        var before = changes;
        var viewer = center.MakeViewer(new MultiplayerTarget.Link("https://sync.example/terminal-share#s.j.k"));
        Assert.Equal(1, center.ViewerCount);
        center.StopAll("NetKitty was locked.");
        Assert.True(changes > before);
        Assert.Equal((ShareState.Ended, "NetKitty was locked."), (live.State, live.EndMessage));
        Assert.False(center.IsSharing([pane]));
        Assert.True(fake.Session.Stopped);
        Assert.Null(center.ShareFor(pane));
        Assert.Equal(0, center.ViewerCount);
        Assert.Null(viewer.EndedMessage); // never started: nothing to leave
    }

    [Fact]
    public async Task WithoutACoreThereIsNothingToJoin()
    {
        var center = new MultiplayerCenter(Inline);
        Assert.Throws<CoreException.NotInitialized>(() => center.MakeViewer(new MultiplayerTarget.Offered("x")));
        await Assert.ThrowsAsync<CoreException.NotInitialized>(() => center.OfferedShares());
    }

    [Fact]
    public async Task TheJoinSheet()
    {
        fake.Offered = [new OfferedTerminalShare("live", "o", false, false, true, "")];
        var center = new MultiplayerCenter(Inline) { Backend = fake };
        var opened = new List<MultiplayerTarget>();
        string? problem = "Sign in to join.";
        var join = new JoinSessionModel(center, target => { opened.Add(target); return problem; });
        var closed = 0;
        join.Close += () => closed++;
        await join.Load();
        Assert.Equal(["live"], join.Offered.Select(s => s.Id));
        Assert.Equal("Watch only", JoinSessionModel.OfferedDetail(join.Offered[0]));

        join.Link = "https://sync.example/team-invite#a";
        Assert.Equal(MultiplayerText.NotALink, join.LinkHint);
        Assert.False(join.JoinLinkCommand.CanExecute(null));
        join.Link = "https://sync.example/terminal-share#s.j.k";
        Assert.Null(join.LinkHint);
        join.JoinLinkCommand.Execute(null);
        Assert.Equal("Sign in to join.", join.Error);
        Assert.Equal(0, closed);

        problem = null;
        join.JoinOfferedCommand.Execute(join.Offered[0]);
        Assert.Equal(new MultiplayerTarget.Offered("live"), opened[^1]);
        Assert.Equal(1, closed);
        Assert.Equal("", join.Link);

        fake.Error = new CoreException.Server(404, "not_found", "", null);
        var quiet = new JoinSessionModel(center, _ => null);
        await quiet.Load();
        Assert.Null(quiet.Error); // a server without shares has nothing to offer
    }
}
