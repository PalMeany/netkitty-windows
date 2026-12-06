using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;
using NetKitty.Logic.App;

namespace NetKitty.Logic.Teams;

/// What teams and shared hosts need from the core. The core in the app; a fake in tests, so
/// that nothing here needs a server. Shared terminals (multiplayer) belong to the terminal area.
public interface ITeamsBackend
{
    Task<TeamRecord[]> ListTeams();
    Task<TeamRecord> CreateTeam(string name);
    Task<string> InviteToTeam(string teamId, string email, TeamRoleKind role);
    Task<string> AcceptTeamInvite(string link);
    Task<TeamMemberRecord[]> ListTeamMembers(string teamId);
    Task<TeamInviteRecord[]> ListTeamInvites(string teamId);
    Task RevokeTeamInvite(string teamId, string inviteId);
    Task SetTeamRole(string teamId, string accountId, TeamRoleKind role);
    Task<ulong> RemoveTeamMember(string teamId, string accountId);
    Task LeaveTeam(string teamId);
    Task DeleteTeam(string teamId);
    Task<TeamSyncSummary> SyncTeams();
    Task<SharedHostRecord> ShareHost(string hostId, string teamId, bool withCredentials);
    VaultRecord[] ListVaults();
    void SetDefaultVault(string? vaultId);
}

public sealed class CoreTeamsBackend(NetKittyCore core) : ITeamsBackend
{
    public Task<TeamRecord[]> ListTeams() => core.ListTeams();
    public Task<TeamRecord> CreateTeam(string name) => core.CreateTeam(name);
    public Task<string> InviteToTeam(string teamId, string email, TeamRoleKind role) => core.InviteToTeam(teamId, email, role);
    public Task<string> AcceptTeamInvite(string link) => core.AcceptTeamInvite(link);
    public Task<TeamMemberRecord[]> ListTeamMembers(string teamId) => core.ListTeamMembers(teamId);
    public Task<TeamInviteRecord[]> ListTeamInvites(string teamId) => core.ListTeamInvites(teamId);
    public Task RevokeTeamInvite(string teamId, string inviteId) => core.RevokeTeamInvite(teamId, inviteId);
    public Task SetTeamRole(string teamId, string accountId, TeamRoleKind role) => core.SetTeamRole(teamId, accountId, role);
    public Task<ulong> RemoveTeamMember(string teamId, string accountId) => core.RemoveTeamMember(teamId, accountId);
    public Task LeaveTeam(string teamId) => core.LeaveTeam(teamId);
    public Task DeleteTeam(string teamId) => core.DeleteTeam(teamId);
    public Task<TeamSyncSummary> SyncTeams() => core.SyncTeams();
    public Task<SharedHostRecord> ShareHost(string hostId, string teamId, bool withCredentials) => core.ShareHost(hostId, teamId, withCredentials);
    public VaultRecord[] ListVaults() => core.ListVaults();
    public void SetDefaultVault(string? vaultId) => core.SetDefaultVault(vaultId);
}

/// How a server that has no teams answers, and what the app says about it.
public static class TeamsSupport
{
    public const string UnsupportedMessage =
        "This server doesn’t support teams yet. Teams, shared hosts and shared sessions need a NetKitty server with teams turned on.";

    /// A route the server does not have. Only a probe (listing teams) may read it this way.
    public static bool IsUnsupported(Exception error) =>
        error is CoreException.Server { status: 404 or 405 or 501 };
}

public static class TeamRoles
{
    public static IReadOnlyList<TeamRoleKind> All { get; } = [TeamRoleKind.Owner, TeamRoleKind.Admin, TeamRoleKind.Member, TeamRoleKind.ReadOnly];
    /// Roles an invite or a change may give. Owner is never given: the creator keeps it.
    public static IReadOnlyList<TeamRoleKind> Assignable { get; } = [TeamRoleKind.Admin, TeamRoleKind.Member, TeamRoleKind.ReadOnly];

    public static string Title(this TeamRoleKind role) => role switch
    {
        TeamRoleKind.Owner => "Owner",
        TeamRoleKind.Admin => "Admin",
        TeamRoleKind.Member => "Member",
        _ => "Read only",
    };

    public static string Summary(this TeamRoleKind role) => role switch
    {
        TeamRoleKind.Owner => "Everything, including deleting the team.",
        TeamRoleKind.Admin => "Edit items, invite and remove people.",
        TeamRoleKind.Member => "Edit items in the team vault.",
        _ => "See and connect to items, but not change them.",
    };

    public static bool CanManageMembers(this TeamRoleKind role) => role is TeamRoleKind.Owner or TeamRoleKind.Admin;
    public static bool CanWrite(this TeamRoleKind role) => role != TeamRoleKind.ReadOnly;

    /// An admin manages members and read-only people; the owner manages everyone but itself.
    public static bool CanManage(this TeamRoleKind role, TeamRoleKind other) => role switch
    {
        TeamRoleKind.Owner => other != TeamRoleKind.Owner,
        TeamRoleKind.Admin => other is TeamRoleKind.Member or TeamRoleKind.ReadOnly,
        _ => false,
    };

    public static string StateLine(this TeamMemberRecord member) =>
        member.Pending ? "Waiting for an admin’s device to hand over the key"
        : member.Verified ? "Key verified" : "Key not verified";
}

/// One `team_id: reason` line from `TeamSyncSummary.Refused`.
public sealed record TeamRefusal(string TeamId, string Reason)
{
    public static TeamRefusal Parse(string line)
    {
        var colon = line.IndexOf(':');
        return colon < 0 ? new("", line.Trim()) : new(line[..colon].Trim(), line[(colon + 1)..].Trim());
    }
}

/// Links people paste. They hold a secret in the fragment, so nothing here logs them, and the
/// UI never shows more of one than it has to.
public static class ShareLink
{
    public enum Kind { TeamInvite, TerminalShare }

    public static Kind? KindOf(string text)
    {
        var trimmed = text.Trim();
        var hash = trimmed.IndexOf('#');
        if (hash < 0 || hash == trimmed.Length - 1) return null;
        var path = trimmed[..hash];
        if (path.EndsWith("/team-invite", StringComparison.Ordinal)) return Kind.TeamInvite;
        if (path.EndsWith("/terminal-share", StringComparison.Ordinal)) return Kind.TerminalShare;
        return null;
    }

    /// The link with its fragment hidden, for a label.
    public static string Redacted(string text)
    {
        var trimmed = text.Trim();
        var hash = trimmed.IndexOf('#');
        return hash < 0 ? trimmed : trimmed[..(hash + 1)] + "…";
    }
}

/// Where a personal host was shared to: the core records each copy under `shared_copies` in
/// the host's extra fields.
public sealed record SharedCopy(string VaultId, string ItemId)
{
    public static IReadOnlyList<SharedCopy> Of(HostRecord host)
    {
        try
        {
            if (JsonNode.Parse(host.ExtraJson)?["shared_copies"] is not JsonArray copies) return [];
            return copies
                .Select(c => (Vault: c?["vault_id"]?.GetValue<string>(), Item: c?["item_id"]?.GetValue<string>()))
                .Where(c => !string.IsNullOrEmpty(c.Vault) && !string.IsNullOrEmpty(c.Item))
                .Select(c => new SharedCopy(c.Vault!, c.Item!))
                .ToList();
        }
        catch
        {
            return [];
        }
    }
}

public enum TeamsAvailability { Unknown, SignedOut, Checking, Available, Unsupported, Failed }

/// Teams for the signed-in account: the list, team sync, and what the Teams page does. As
/// `TeamsModel` on the Mac. The core does the cryptography.
public sealed partial class TeamsModel : ObservableObject
{
    [ObservableProperty] private TeamsAvailability availability = TeamsAvailability.Unknown;
    [ObservableProperty] private string? failure;
    [ObservableProperty] private IReadOnlyList<TeamRecord> teams = [];
    /// What the last team sync refused. These can mean the server is misbehaving, so they stay
    /// until a sync comes back clean or the user dismisses them.
    [ObservableProperty] private IReadOnlyList<TeamRefusal> refusals = [];
    [ObservableProperty] private bool isSyncing;
    [ObservableProperty] private string? lastSyncError;

    public ITeamsBackend? Backend { get; set; }
    public Func<bool> IsSignedIn { get; set; } = () => false;
    /// Team sync changed what vaults or items are here, so the vault reloads.
    public Action? OnVaultsChanged { get; set; }
    /// How often team sync runs while signed in and unlocked.
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(180);
    CancellationTokenSource? ticker;

    public bool IsAvailable => Availability == TeamsAvailability.Available;

    /// The page's line when teams can't be used, or null when they can.
    public string? UnavailableMessage => Availability switch
    {
        TeamsAvailability.SignedOut => "Sign in to use teams. Teams share a vault between accounts on the same server.",
        TeamsAvailability.Unsupported => TeamsSupport.UnsupportedMessage,
        TeamsAvailability.Failed => Failure,
        _ => null,
    };

    partial void OnAvailabilityChanged(TeamsAvailability value)
    {
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(UnavailableMessage));
    }

    public TeamRecord? Team(string id) => Teams.FirstOrDefault(t => t.Id == id);

    /// Teams whose vault this account may write, for Share to Team.
    public IReadOnlyList<TeamRecord> WritableTeams => Teams.Where(t => t.Role.CanWrite() && !t.Pending).ToList();

    partial void OnTeamsChanged(IReadOnlyList<TeamRecord> value) => OnPropertyChanged(nameof(WritableTeams));

    public static string DisplayName(TeamRecord team)
    {
        var name = team.Name?.Trim() ?? "";
        return name.Length == 0 ? (team.Pending ? "Invited team" : "Team") : name;
    }

    // Lifecycle

    /// After unlocking: team sync, the list, and the timer. Nothing for a local vault.
    public async Task DidUnlock()
    {
        if (!IsSignedIn())
        {
            Reset();
            Availability = TeamsAvailability.SignedOut;
            return;
        }
        await Sync();
        await Refresh();
        StartTicker();
    }

    /// Locked, signed out or the vault removed: forget what the account had.
    public void Reset()
    {
        ticker?.Cancel();
        ticker = null;
        Availability = TeamsAvailability.Unknown;
        Teams = [];
        IsSyncing = false;
        LastSyncError = null;
    }

    void StartTicker()
    {
        ticker?.Cancel();
        if (!IsAvailable) return;
        var source = ticker = new CancellationTokenSource();
        _ = Tick(source.Token);
    }

    async Task Tick(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try { await Task.Delay(Interval, token); }
            catch (OperationCanceledException) { return; }
            await Sync();
        }
    }

    // Reading

    /// Lists the teams, which is also how a server without teams is noticed.
    public async Task Refresh()
    {
        if (Backend is not { } backend) return;
        if (!IsSignedIn())
        {
            Availability = TeamsAvailability.SignedOut;
            Teams = [];
            return;
        }
        if (Availability != TeamsAvailability.Available) Availability = TeamsAvailability.Checking;
        try
        {
            Teams = (await backend.ListTeams())
                .OrderBy(DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
            Availability = TeamsAvailability.Available;
        }
        catch (Exception error)
        {
            Teams = [];
            Failure = error.DisplayMessage();
            Availability = TeamsSupport.IsUnsupported(error) ? TeamsAvailability.Unsupported : TeamsAvailability.Failed;
            OnPropertyChanged(nameof(UnavailableMessage));
        }
    }

    /// Team sync: new keys, rotations, confirming members. On unlock, on a timer, and when
    /// item sync says a team key is stale. A server without teams is left alone.
    public async Task Sync()
    {
        if (Backend is not { } backend || !IsSignedIn() || IsSyncing || Availability == TeamsAvailability.Unsupported) return;
        IsSyncing = true;
        try
        {
            var summary = await backend.SyncTeams();
            LastSyncError = null;
            Record(summary);
            if (summary.KeysTaken + summary.Rekeyed + summary.RemovedVaults + summary.Rotated > 0) await Refresh();
            OnVaultsChanged?.Invoke();
        }
        catch (Exception error)
        {
            if (TeamsSupport.IsUnsupported(error))
            {
                Availability = TeamsAvailability.Unsupported;
                ticker?.Cancel();
                ticker = null;
            }
            else if (!error.IsRateLimited())
            {
                LastSyncError = error.DisplayMessage();
            }
        }
        finally
        {
            IsSyncing = false;
        }
    }

    public void Record(TeamSyncSummary summary) => Refusals = summary.Refused.Select(TeamRefusal.Parse).ToList();

    public void DismissRefusals() => Refusals = [];

    /// The team a refusal names, as the user knows it.
    public string TeamName(TeamRefusal refusal) => Team(refusal.TeamId) is { } team ? DisplayName(team) : "A team";

    // Teams

    ITeamsBackend RequireBackend()
    {
        if (Backend is not { } backend) throw new CoreException.NotInitialized();
        if (!IsSignedIn()) throw new CoreException.NotSignedIn();
        return backend;
    }

    public async Task<TeamRecord> Create(string name)
    {
        var backend = RequireBackend();
        var trimmed = name.Trim();
        if (trimmed.Length == 0) throw new CoreException.InvalidInput("a team needs a name");
        var team = await backend.CreateTeam(trimmed);
        await Refresh();
        OnVaultsChanged?.Invoke();
        return team;
    }

    /// Returns the invite link, which the user hands over themselves.
    public Task<string> Invite(string teamId, string email, TeamRoleKind role)
    {
        var backend = RequireBackend();
        var cleaned = AccountEmail.Cleaned(email);
        if (!cleaned.Contains('@')) throw new CoreException.InvalidInput("enter an email address");
        if (role == TeamRoleKind.Owner) throw new CoreException.InvalidInput("a team has one owner");
        return backend.InviteToTeam(teamId, cleaned, role);
    }

    /// Accepts a pasted invite link. The team stays pending until an admin's device hands over
    /// the key, which a later team sync brings.
    public async Task<string> Accept(string link)
    {
        var backend = RequireBackend();
        var trimmed = link.Trim();
        if (ShareLink.KindOf(trimmed) != ShareLink.Kind.TeamInvite)
            throw new CoreException.InvalidInput("that is not a team invite link");
        var teamId = await backend.AcceptTeamInvite(trimmed);
        await Sync();
        await Refresh();
        return teamId;
    }

    public async Task<IReadOnlyList<TeamMemberRecord>> Members(string teamId) =>
        (await RequireBackend().ListTeamMembers(teamId))
            .OrderBy(m => TeamRoles.All.ToList().IndexOf(m.Role))
            .ThenBy(m => m.Email, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    public async Task<IReadOnlyList<TeamInviteRecord>> Invites(string teamId) => await RequireBackend().ListTeamInvites(teamId);

    public Task RevokeInvite(string teamId, string inviteId) => RequireBackend().RevokeTeamInvite(teamId, inviteId);

    public Task SetRole(string teamId, TeamMemberRecord member, TeamRoleKind role)
    {
        if (Team(teamId)?.Role is not { } mine || !mine.CanManage(member.Role) || !mine.CanManage(role))
            throw new CoreException.InvalidInput("your role can’t make that change");
        return RequireBackend().SetTeamRole(teamId, member.AccountId, role);
    }

    /// Removes a member. The team key rotates, so what is written from now on is out of their
    /// reach; what they already synced stays with them.
    public async Task<ulong> Remove(string teamId, TeamMemberRecord member)
    {
        if (Team(teamId)?.Role is not { } mine || !mine.CanManage(member.Role))
            throw new CoreException.InvalidInput("your role can’t remove that member");
        var epoch = await RequireBackend().RemoveTeamMember(teamId, member.AccountId);
        OnVaultsChanged?.Invoke();
        return epoch;
    }

    public async Task Leave(string teamId)
    {
        if (Team(teamId)?.Role == TeamRoleKind.Owner)
            throw new CoreException.InvalidInput("the owner can’t leave; delete the team instead");
        await RequireBackend().LeaveTeam(teamId);
        await Refresh();
        OnVaultsChanged?.Invoke();
    }

    public async Task Delete(string teamId)
    {
        if (Team(teamId)?.Role != TeamRoleKind.Owner)
            throw new CoreException.InvalidInput("only the owner can delete a team");
        await RequireBackend().DeleteTeam(teamId);
        await Refresh();
        OnVaultsChanged?.Invoke();
    }

    /// Copies a host into a team's vault. Without credentials only the username goes.
    public async Task<SharedHostRecord> Share(string hostId, string teamId, bool withCredentials)
    {
        if (Team(teamId) is not { } team || !team.Role.CanWrite() || team.Pending)
            throw new CoreException.InvalidInput("you can’t add hosts to that team");
        var shared = await RequireBackend().ShareHost(hostId, teamId, withCredentials);
        OnVaultsChanged?.Invoke();
        return shared;
    }
}

/// The vaults on this device and which one the Vaults tab shows, for the switcher by the
/// Vaults tab. The vault area's model owns the selection; it sets `Selected` and `Select`
/// from its `Init`. Until then the switcher keeps its own choice in the preferences.
public sealed partial class VaultSwitcherModel(AppModel app) : ObservableObject
{
    [ObservableProperty] private IReadOnlyList<VaultRecord> vaults = [];

    /// The vault in view. Set by the vault area to its own.
    public Func<string?>? Selected { get; set; }
    /// Shows a vault on the Vaults tab. Set by the vault area to its own.
    public Action<string>? Select { get; set; }

    public bool HasTeamVaults => Vaults.Count > 1;
    public string? SelectedId => Selected?.Invoke() ?? app.Preferences.GetString(PreferenceKeys.SelectedVault)
        ?? Vaults.FirstOrDefault(v => v.Role == "owner")?.Id;

    public static string Title(VaultRecord vault) =>
        vault.Role == "owner" ? (string.IsNullOrWhiteSpace(vault.Name) ? "Personal" : vault.Name!.Trim())
        : string.IsNullOrWhiteSpace(vault.Name) ? "Team vault" : vault.Name!.Trim();

    public static string Kind(VaultRecord vault) =>
        vault.Role == "owner" ? "Your vault" : vault.Writable ? "Team vault" : "Read only";

    public void Reload()
    {
        try
        {
            Vaults = (app.Core?.ListVaults() ?? [])
                .OrderBy(v => v.Role == "owner" ? 0 : 1)
                .ThenBy(Title, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch
        {
            Vaults = [];
        }
        OnPropertyChanged(nameof(HasTeamVaults));
        OnPropertyChanged(nameof(SelectedId));
    }

    /// Shows a vault, and makes it where new items go when it can take them.
    public void Choose(string vaultId)
    {
        if (Select is { } select) select(vaultId);
        else
        {
            app.Preferences.Set(PreferenceKeys.SelectedVault, vaultId);
            if (Vaults.FirstOrDefault(v => v.Id == vaultId) is { Writable: true }) app.Core?.SetDefaultVault(vaultId);
        }
        OnPropertyChanged(nameof(SelectedId));
    }
}
