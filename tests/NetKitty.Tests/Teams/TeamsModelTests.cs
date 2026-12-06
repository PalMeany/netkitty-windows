using NetKitty.Core.Ffi;
using NetKitty.Logic.Teams;
using Xunit;

namespace NetKitty.Tests.Teams;

/// Teams against a fake backend: nothing here reaches a server.
public class TeamsModelTests
{
    sealed class FakeBackend : ITeamsBackend
    {
        public List<TeamRecord> TeamList = new();
        public Exception? ListError;
        public TeamSyncSummary Summary = new(0, 0, 0, 0, 0, []);
        public int Syncs;
        public List<string> Calls = new();

        public Task<TeamRecord[]> ListTeams() => ListError is { } e ? Task.FromException<TeamRecord[]>(e) : Task.FromResult(TeamList.ToArray());
        public Task<TeamRecord> CreateTeam(string name)
        {
            var team = Team("t" + (TeamList.Count + 1), name, TeamRoleKind.Owner);
            TeamList.Add(team);
            return Task.FromResult(team);
        }
        public Task<string> InviteToTeam(string teamId, string email, TeamRoleKind role) { Calls.Add($"invite {email} {role}"); return Task.FromResult("https://x/team-invite#secret"); }
        public Task<string> AcceptTeamInvite(string link) { TeamList.Add(Team("joined", null, TeamRoleKind.Member, pending: true)); return Task.FromResult("joined"); }
        public Task<TeamMemberRecord[]> ListTeamMembers(string teamId) => Task.FromResult(new[]
        {
            new TeamMemberRecord("b", "zed@x", TeamRoleKind.Member, false, "k", true),
            new TeamMemberRecord("a", "amy@x", TeamRoleKind.Member, false, "k", false),
            new TeamMemberRecord("o", "own@x", TeamRoleKind.Owner, false, "k", true),
        });
        public Task<TeamInviteRecord[]> ListTeamInvites(string teamId) => Task.FromResult(Array.Empty<TeamInviteRecord>());
        public Task RevokeTeamInvite(string teamId, string inviteId) { Calls.Add("revoke"); return Task.CompletedTask; }
        public Task SetTeamRole(string teamId, string accountId, TeamRoleKind role) { Calls.Add($"role {accountId} {role}"); return Task.CompletedTask; }
        public Task<ulong> RemoveTeamMember(string teamId, string accountId) { Calls.Add($"remove {accountId}"); return Task.FromResult(2UL); }
        public Task LeaveTeam(string teamId) { TeamList.RemoveAll(t => t.Id == teamId); return Task.CompletedTask; }
        public Task DeleteTeam(string teamId) { TeamList.RemoveAll(t => t.Id == teamId); return Task.CompletedTask; }
        public Task<TeamSyncSummary> SyncTeams() { Syncs++; return Task.FromResult(Summary); }
        public Task<SharedHostRecord> ShareHost(string hostId, string teamId, bool withCredentials) { Calls.Add($"share {hostId} {withCredentials}"); return Task.FromResult(new SharedHostRecord("copy", null, null)); }
        public VaultRecord[] ListVaults() => [];
        public void SetDefaultVault(string? vaultId) { }
    }

    static TeamRecord Team(string id, string? name, TeamRoleKind role, bool pending = false) =>
        new(id, "v-" + id, name, role, pending, 1, false);

    static (TeamsModel, FakeBackend) Model(bool signedIn = true)
    {
        var backend = new FakeBackend();
        var model = new TeamsModel { Backend = backend, IsSignedIn = () => signedIn, Interval = TimeSpan.FromHours(1) };
        return (model, backend);
    }

    [Fact]
    public async Task ALocalVaultHasNoTeams()
    {
        var (model, backend) = Model(signedIn: false);
        await model.DidUnlock();
        Assert.Equal(TeamsAvailability.SignedOut, model.Availability);
        Assert.NotNull(model.UnavailableMessage);
        Assert.Equal(0, backend.Syncs);
    }

    [Fact]
    public async Task UnlockingSyncsAndListsByName()
    {
        var (model, backend) = Model();
        backend.TeamList.AddRange([Team("2", "zeta", TeamRoleKind.Member), Team("1", "Alpha", TeamRoleKind.ReadOnly), Team("3", null, TeamRoleKind.Admin, pending: true)]);
        var changed = 0;
        model.OnVaultsChanged = () => changed++;
        await model.DidUnlock();
        Assert.True(model.IsAvailable);
        Assert.Equal(["Alpha", "Invited team", "zeta"], model.Teams.Select(TeamsModel.DisplayName));
        Assert.Equal(["zeta"], model.WritableTeams.Select(TeamsModel.DisplayName));
        Assert.Equal(1, backend.Syncs);
        Assert.Equal(1, changed);
        model.Reset();
        Assert.Empty(model.Teams);
    }

    [Fact]
    public async Task AServerWithoutTeamsIsUnsupportedAndLeftAlone()
    {
        var (model, backend) = Model();
        backend.ListError = new CoreException.Server(404, "not_found", "no", null);
        await model.Refresh();
        Assert.Equal(TeamsAvailability.Unsupported, model.Availability);
        Assert.Equal(TeamsSupport.UnsupportedMessage, model.UnavailableMessage);
        await model.Sync();
        Assert.Equal(0, backend.Syncs);
    }

    [Fact]
    public async Task OtherFailuresSayWhy()
    {
        var (model, backend) = Model();
        backend.ListError = new CoreException.Network("offline");
        await model.Refresh();
        Assert.Equal(TeamsAvailability.Failed, model.Availability);
        Assert.Contains("offline", model.UnavailableMessage);
    }

    [Fact]
    public async Task RefusalsStayUntilDismissed()
    {
        var (model, backend) = Model();
        backend.TeamList.Add(Team("t1", "ops", TeamRoleKind.Admin));
        backend.Summary = new TeamSyncSummary(0, 0, 0, 0, 0, ["t1: key failed its check", "odd line"]);
        await model.Refresh();
        await model.Sync();
        Assert.Equal(2, model.Refusals.Count);
        Assert.Equal("ops", model.TeamName(model.Refusals[0]));
        Assert.Equal("A team", model.TeamName(model.Refusals[1]));
        Assert.Equal("odd line", model.Refusals[1].Reason);
        model.DismissRefusals();
        Assert.Empty(model.Refusals);
    }

    [Fact]
    public async Task RolesDecideWhoManagesWhom()
    {
        var (model, backend) = Model();
        backend.TeamList.Add(Team("t1", "ops", TeamRoleKind.Admin));
        await model.Refresh();
        var members = await model.Members("t1");
        Assert.Equal(["own@x", "amy@x", "zed@x"], members.Select(m => m.Email));
        await Assert.ThrowsAsync<CoreException.InvalidInput>(() => model.SetRole("t1", members[0], TeamRoleKind.Member));
        await Assert.ThrowsAsync<CoreException.InvalidInput>(() => model.SetRole("t1", members[1], TeamRoleKind.Admin));
        await model.SetRole("t1", members[1], TeamRoleKind.ReadOnly);
        await model.Remove("t1", members[2]);
        Assert.Equal(["role a ReadOnly", "remove b"], backend.Calls);
        Assert.True(TeamRoleKind.Owner.CanManage(TeamRoleKind.Admin));
        Assert.False(TeamRoleKind.Member.CanManage(TeamRoleKind.ReadOnly));
    }

    [Fact]
    public async Task InvitesNeedAnAddressAndNeverMakeAnOwner()
    {
        var (model, backend) = Model();
        Assert.Throws<CoreException.InvalidInput>(() => { _ = model.Invite("t1", "nobody", TeamRoleKind.Member); });
        Assert.Throws<CoreException.InvalidInput>(() => { _ = model.Invite("t1", "a@b", TeamRoleKind.Owner); });
        Assert.Equal("https://x/team-invite#secret", await model.Invite("t1", " a@b ", TeamRoleKind.Admin));
        Assert.Equal(["invite a@b Admin"], backend.Calls);
    }

    [Fact]
    public async Task JoiningTakesOnlyAnInviteLink()
    {
        var (model, _) = Model();
        await Assert.ThrowsAsync<CoreException.InvalidInput>(() => model.Accept("https://x/terminal-share#abc"));
        Assert.Equal("joined", await model.Accept("https://x/team-invite#abc"));
        Assert.True(model.Team("joined")!.Pending);
    }

    [Fact]
    public async Task OwnersDeleteOthersLeave()
    {
        var (model, backend) = Model();
        backend.TeamList.AddRange([Team("mine", "a", TeamRoleKind.Owner), Team("theirs", "b", TeamRoleKind.Member)]);
        await model.Refresh();
        await Assert.ThrowsAsync<CoreException.InvalidInput>(() => model.Leave("mine"));
        await Assert.ThrowsAsync<CoreException.InvalidInput>(() => model.Delete("theirs"));
        await model.Leave("theirs");
        await model.Delete("mine");
        Assert.Empty(model.Teams);
    }

    [Fact]
    public async Task SharingNeedsAWritableTeam()
    {
        var (model, backend) = Model();
        backend.TeamList.AddRange([Team("ro", "a", TeamRoleKind.ReadOnly), Team("rw", "b", TeamRoleKind.Member)]);
        await model.Refresh();
        await Assert.ThrowsAsync<CoreException.InvalidInput>(() => model.Share("h1", "ro", false));
        await model.Share("h1", "rw", true);
        Assert.Equal(["share h1 True"], backend.Calls);
    }

    [Fact]
    public async Task CreatingNeedsAName()
    {
        var (model, _) = Model();
        await Assert.ThrowsAsync<CoreException.InvalidInput>(() => model.Create("  "));
        var team = await model.Create(" ops ");
        Assert.Equal("ops", team.Name);
        Assert.Single(model.Teams);
    }

    [Fact]
    public void ReadsLinksWithoutShowingTheirSecret()
    {
        Assert.Equal(ShareLink.Kind.TeamInvite, ShareLink.KindOf(" https://s/team-invite#k "));
        Assert.Equal(ShareLink.Kind.TerminalShare, ShareLink.KindOf("https://s/terminal-share#k"));
        Assert.Null(ShareLink.KindOf("https://s/team-invite#"));
        Assert.Null(ShareLink.KindOf("https://s/other#k"));
        Assert.Equal("https://s/team-invite#…", ShareLink.Redacted("https://s/team-invite#secret"));
    }

    [Fact]
    public void ReadsSharedCopies()
    {
        var host = TestData.Host("web", "192.0.2.1") with
        {
            ExtraJson = """{"shared_copies":[{"vault_id":"v1","item_id":"i1"},{"vault_id":"","item_id":"x"}]}""",
        };
        Assert.Equal([new SharedCopy("v1", "i1")], SharedCopy.Of(host));
        Assert.Empty(SharedCopy.Of(TestData.Host("a", "b") with { ExtraJson = "not json" }));
    }
}
