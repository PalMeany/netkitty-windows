using System.Text;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Terminal;
using Xunit;
using static NetKitty.Tests.Terminal.Multiplayer;

namespace NetKitty.Tests.Terminal;

public class MultiplayerShareTests
{
    static readonly DateTimeOffset Noon = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    readonly FakeMultiplayerBackend fake = new();
    readonly List<byte> written = [];

    async Task<MultiplayerShare> LiveShare(ShareSettings? settings = null, (int, int)? size = null)
    {
        var center = new MultiplayerCenter(Inline, () => Noon) { Backend = fake };
        var share = center.MakeShare(Guid.NewGuid(), "web-1");
        share.WriteToShell = bytes => written.AddRange(bytes);
        var (cols, rows) = size ?? (120, 40);
        share.CurrentSize = () => (cols, rows);
        await share.Start(fake, settings ?? new ShareSettings());
        return share;
    }

    [Fact]
    public async Task StartingSendsTheOptionsAndTheSizeAndShowsTheLink()
    {
        var share = await LiveShare(new ShareSettings
        {
            Expiry = ShareExpiry.FourHours,
            Grants = [new TerminalShareGrant("m1", true)],
        });
        Assert.Equal(ShareState.Live, share.State);
        Assert.True(share.IsLive);
        Assert.Equal(fake.Session.ShareLink, share.Link);
        Assert.Equal(14400UL, fake.LastOptions?.ExpiresInSecs);
        Assert.True(fake.LastOptions?.AllowLink);
        Assert.False(fake.LastOptions?.Grants[0].CanType); // Only me: nobody types, grant or not
        Assert.Equal([false], fake.Session.Allowed);
        Assert.Equal(["120x40"], fake.Session.Sizes);
        Assert.False(share.InputAllowed);
        Assert.Equal(Noon, share.StartedAt);
        Assert.Equal(Noon.AddHours(4), share.ExpiresAt);
    }

    [Fact]
    public async Task OutputIsForwardedInFramesTheServerTakes()
    {
        var share = await LiveShare();
        share.TerminalOutput(Enumerable.Repeat((byte)0x41, MultiplayerShare.ChunkSize * 2 + 10).ToArray());
        share.TerminalOutput([]);
        Assert.Equal([MultiplayerShare.ChunkSize, MultiplayerShare.ChunkSize, 10], fake.Session.Output.Select(o => o.Length));
        share.TerminalResized(120, 40);
        share.TerminalResized(100, 30);
        Assert.Equal(["120x40", "100x30"], fake.Session.Sizes); // the same size twice is sent once
    }

    [Fact]
    public async Task ViewerKeysReachTheShellOnlyWhenBothSwitchesAreOn()
    {
        var share = await LiveShare(new ShareSettings { Typing = ShareTyping.Chosen });
        Assert.Equal([true], fake.Session.Allowed);
        var d = fake.Delegate!;
        d.OnPresence([Participant("owner", owner: true), Participant("p1"), Participant("p2")]);
        Assert.Equal(["p1", "p2"], share.Participants.Select(p => p.Id)); // the owner is not a viewer
        Assert.Equal("Watching (2)", share.WatchingTitle);

        d.OnInput("p1", "ls\r"u8.ToArray());
        Assert.Empty(written); // p1 was not let type

        share.SetCanType("p1", true);
        Assert.True(fake.Session.CanType["p1"]);
        Assert.True(share.Participants[0].CanType);
        d.OnInput("p1", "ls\r"u8.ToArray());
        Assert.Equal("ls\r"u8.ToArray(), written);

        share.SetInputAllowed(false);
        Assert.Equal([true, false], fake.Session.Allowed);
        d.OnInput("p1", "rm\r"u8.ToArray());
        d.OnInput("p2", "x"u8.ToArray());
        Assert.Equal("ls\r"u8.ToArray(), written); // the owner's switch drops everything
    }

    [Fact]
    public async Task EveryoneWhoJoinsMayTypeUntilTurnedOff()
    {
        var share = await LiveShare(new ShareSettings { Typing = ShareTyping.Everyone });
        var d = fake.Delegate!;
        d.OnPresence([Participant("p1")]);
        Assert.True(share.Participants[0].CanType);
        Assert.True(fake.Session.CanType["p1"]);
        share.SetCanType("p1", false);
        d.OnPresence([Participant("p1", canType: false)]);
        Assert.False(fake.Session.CanType["p1"]); // a choice made by hand stays
        Assert.False(share.Participants[0].CanType);
    }

    [Fact]
    public async Task KickStopAndTheServerEndingIt()
    {
        var share = await LiveShare();
        var finished = 0;
        share.OnFinished = () => finished++;
        fake.Delegate!.OnPresence([Participant("p1"), Participant("p2")]);
        share.Kick("p1");
        Assert.Equal(["p1"], fake.Session.Kicked);
        Assert.Equal(["p2"], share.Participants.Select(p => p.Id));
        share.Kick("owner");
        Assert.Equal(["p1"], fake.Session.Kicked);

        fake.Delegate!.OnEnded("expired\u001b[31m");
        Assert.True(share.IsOver);
        Assert.Equal(ShareState.Ended, share.State);
        Assert.Equal("expired[31m", share.EndMessage);
        Assert.Null(share.Link);
        Assert.Empty(share.Participants);
        Assert.True(fake.Session.Disposed);
        Assert.Equal(1, finished);
        share.TerminalOutput([1, 2, 3]);
        Assert.Empty(fake.Session.Output); // nothing goes out after the end
        fake.Delegate!.OnPresence([Participant("p3")]);
        Assert.Empty(share.Participants);
    }

    [Fact]
    public async Task StoppingSaysWhy()
    {
        var share = await LiveShare();
        share.Stop();
        Assert.True(fake.Session.Stopped);
        Assert.Equal((ShareState.Ended, "You stopped sharing."), (share.State, share.EndMessage));
        share.SetInputAllowed(true);
        Assert.Equal([false], fake.Session.Allowed);
    }

    [Fact]
    public async Task StoppedWhileStartingLeavesTheSessionItGets()
    {
        fake.Gate = new TaskCompletionSource();
        var share = new MultiplayerShare(Guid.NewGuid(), "x", Inline);
        var starting = share.Start(fake, new ShareSettings());
        Assert.True(share.IsStarting);
        share.Stop("The terminal was closed.");
        fake.Gate.SetResult();
        await starting;
        Assert.Equal((ShareState.Ended, "The terminal was closed."), (share.State, share.EndMessage));
        Assert.True(fake.Session.Stopped);
        Assert.True(fake.Session.Disposed);
        Assert.Null(share.Link);
    }

    [Fact]
    public async Task AServerWithoutSharesSaysSo()
    {
        fake.Error = new CoreException.Server(404, "not_found", "", null);
        var share = new MultiplayerShare(Guid.NewGuid(), "x", Inline);
        await share.Start(fake, new ShareSettings());
        Assert.Equal((ShareState.Failed, MultiplayerText.SessionsUnsupported), (share.State, share.EndMessage));

        fake.Error = new CoreException.NotSignedIn();
        share = new MultiplayerShare(Guid.NewGuid(), "x", Inline);
        await share.Start(fake, new ShareSettings());
        Assert.Equal((ShareState.Failed, "You are not signed in."), (share.State, share.EndMessage));
    }

    [Fact]
    public async Task ViewerNamesAreCleaned()
    {
        var share = await LiveShare();
        fake.Delegate!.OnPresence([Participant("p1", email: "eve‮moc.example@"), Participant("p2", email: "")]);
        Assert.Equal("eve⟦U+202E⟧moc.example@", share.Participants[0].Name);
        Assert.Equal("Someone", share.Participants[1].Name);
    }

    [Fact]
    public async Task CoreThreadCallbacksArePostedInOrderAndCoalesced()
    {
        var posted = new Queue<Action>();
        var share = new MultiplayerShare(Guid.NewGuid(), "x", posted.Enqueue);
        share.WriteToShell = bytes => written.AddRange(bytes);
        await share.Start(fake, new ShareSettings { Typing = ShareTyping.Everyone });
        var d = fake.Delegate!;
        d.OnPresence([Participant("p1")]);
        d.OnInput("p1", "a"u8.ToArray());
        d.OnInput("p1", "b"u8.ToArray());
        Assert.Single(posted);
        Assert.Empty(share.Participants); // nothing changes off the UI thread
        posted.Dequeue()();
        Assert.Equal("ab", Encoding.UTF8.GetString(written.ToArray()));
        d.OnEnded("bye");
        d.OnInput("p1", "c"u8.ToArray()); // after the end: dropped
        posted.Dequeue()();
        Assert.Empty(posted);
        Assert.Equal("ab", Encoding.UTF8.GetString(written.ToArray()));
        Assert.Equal("bye", share.EndMessage);
    }

    [Fact]
    public void SettingsNeedSomeoneToReachThem()
    {
        var settings = new ShareSettings();
        Assert.True(settings.CanStart);
        settings = settings with { AllowLink = false };
        Assert.False(settings.CanStart);
        settings = settings with { Grants = [new TerminalShareGrant("a", true)], Typing = ShareTyping.Chosen };
        Assert.True(settings.CanStart);
        Assert.True(settings.Options.Grants[0].CanType);
        Assert.Equal(3600UL, settings.Options.ExpiresInSecs);
    }
}

public class ShareOptionsFormTests
{
    [Fact]
    public async Task MembersComeFromJoinedTeamsOnceWithoutMe()
    {
        var fake = new FakeMultiplayerBackend
        {
            Teams =
            [
                new TeamRecord("t1", "v1", "Ops", TeamRoleKind.Member, false, 1, false),
                new TeamRecord("t2", "v2", "Dev", TeamRoleKind.Member, false, 1, false),
                new TeamRecord("t3", "v3", null, TeamRoleKind.Member, true, 0, false),
                new TeamRecord("gone", "v4", "Gone", TeamRoleKind.Member, false, 1, false),
            ],
        };
        fake.Members["t1"] = [Member("me", "me@example.com"), Member("b", "bob@example.com"), Member("p", "pending@example.com", pending: true)];
        fake.Members["t2"] = [Member("b", "bob@example.com"), Member("a", "alice@example.com")];
        fake.Members["t3"] = [Member("x", "x@example.com")];
        var form = new ShareOptionsForm();
        await form.LoadMembers(fake, "me");
        Assert.Equal(["alice@example.com", "bob@example.com"], form.Members.Select(m => m.Email));
    }

    [Fact]
    public async Task ChoicesBecomeSettings()
    {
        var fake = new FakeMultiplayerBackend { Teams = [new TeamRecord("t1", "v1", "Ops", TeamRoleKind.Member, false, 1, false)] };
        fake.Members["t1"] = [Member("a", "alice@example.com"), Member("b", "bob@example.com")];
        var form = new ShareOptionsForm();
        await form.LoadMembers(fake, null);
        form.AllowLink = false;
        Assert.False(form.CanStart);
        var alice = form.Members[0];
        Assert.False(alice.ShowsCanType);
        alice.IsOffered = true;
        Assert.True(form.CanStart);
        Assert.False(alice.ShowsCanType); // Only me
        form.Typing = ShareTyping.Chosen;
        Assert.True(alice.ShowsCanType);
        alice.CanType = true;
        form.Expiry = ShareExpiry.FifteenMinutes;
        var settings = form.Settings;
        Assert.Equal(ShareExpiry.FifteenMinutes, settings.Expiry);
        Assert.Equal([new TerminalShareGrant("a", true)], settings.Grants);
        alice.IsOffered = false;
        Assert.False(alice.CanType);
        Assert.Empty(form.Settings.Grants);
        Assert.False(form.CanStart);
    }

    [Fact]
    public void Words()
    {
        Assert.Equal("Only me", ShareTyping.Nobody.Title());
        Assert.Equal("24 hours", ShareExpiry.OneDay.Title());
        Assert.Contains("trust", ShareTyping.Everyone.Detail());
        Assert.Equal(4, ShareChoiceText.AllExpiries.Length);
        Assert.StartsWith("Sign in", MultiplayerText.NotShareableReason(false, true));
        Assert.StartsWith("Only SSH", MultiplayerText.NotShareableReason(true, true));
        Assert.StartsWith("Connect first", MultiplayerText.NotShareableReason(true, false));
    }
}
