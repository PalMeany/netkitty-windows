using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NetKitty.App.Settings;
using NetKitty.App.Shell;
using NetKitty.Core.Ffi;
using NetKitty.Logic.App;
using NetKitty.Logic.Teams;

namespace NetKitty.App.Teams;

/// Settings → Teams: create, join and manage teams. As TeamsManagementView on the Mac. The
/// Teams… entry of the vault switcher opens this page too.
public sealed class TeamsSettingsPage : UserControl, IDisposable
{
    readonly AppModel app;
    readonly TeamsModel teams;
    readonly StackPanel page = new() { Spacing = 16 };
    string? selectedTeamId;
    string newTeamName = "";
    string joinLink = "";
    string? notice;
    string? error;
    bool working;
    TeamDetail? detail;

    public TeamsSettingsPage(AppModel app)
    {
        this.app = app;
        teams = app.Teams;
        Content = page;
        teams.PropertyChanged += OnChanged;
        app.PropertyChanged += OnChanged;
        Build();
        _ = Load();
    }

    public void Dispose()
    {
        teams.PropertyChanged -= OnChanged;
        app.PropertyChanged -= OnChanged;
    }

    async Task Load()
    {
        await teams.Refresh();
        selectedTeamId ??= teams.Teams.FirstOrDefault()?.Id;
        Build();
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TeamsModel.Teams) or nameof(TeamsModel.Availability) or nameof(TeamsModel.Refusals)
            or nameof(AppModel.Status) or nameof(AppModel.Phase))
            DispatcherQueue.TryEnqueue(Build);
    }

    void Build()
    {
        page.Children.Clear();
        var signedIn = app.IsSignedIn;
        if (!signedIn)
        {
            page.Children.Add(SettingsCards.Card("Teams", null,
                Form.Text("Sign in to use teams. A team shares a vault between accounts on the same server, end-to-end encrypted."),
                Form.Primary("Sign In…", () => { LiveMode.Bring(App.MainWindow); app.Present(new SignInFlow(app)); }, "teamsSignIn")));
            return;
        }
        if (app.IsLocked)
        {
            page.Children.Add(SettingsCards.Card("Teams", null, Form.Text("Unlock NetKitty to manage your teams.")));
            return;
        }
        if (teams.UnavailableMessage is { } message)
        {
            var text = Form.Text(message);
            AutomationProperties.SetAutomationId(text, "teamsUnavailable");
            page.Children.Add(SettingsCards.Card("Teams", null, text,
                Form.Button("Try Again", () => _ = teams.Refresh(), "teamsRetry", "NkChipButtonStyle")));
            return;
        }
        if (teams.Refusals.Count > 0) page.Children.Add(RefusalBanner.Make(teams));
        page.Children.Add(TeamList());
        if (selectedTeamId is { } id && teams.Team(id) is { } team)
        {
            if (detail?.Team.Id != team.Id || detail.Team != team) detail = new TeamDetail(teams, team, () => { selectedTeamId = null; Build(); });
            page.Children.Add(detail);
        }
        page.Children.Add(SettingsCards.Card("What the server sees",
            "Items, team names and invite secrets are encrypted on your devices. The server sees who is in each team, their roles and email addresses, and who shares a terminal with whom."));
    }

    UIElement TeamList()
    {
        var rows = new List<UIElement>();
        if (teams.Availability == TeamsAvailability.Checking && teams.Teams.Count == 0)
            rows.Add(new ProgressRing { IsActive = true, Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Left });
        else if (teams.Teams.Count == 0)
            rows.Add(Form.Text("You are not in a team yet. Create one, or join with an invite link someone sent you."));
        foreach (var team in teams.Teams)
        {
            var row = SettingsCards.Row(TeamsModel.DisplayName(team),
                team.Pending ? "Waiting for the key from an admin" : team.Role.Title(), null);
            var button = new Button
            {
                Style = Form.Style("NkToolbarButtonStyle"), Content = row, MinHeight = 44,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = team.Id == selectedTeamId ? Form.Brush("NkBgSelectedBrush") : null,
            };
            var id = team.Id;
            button.Click += (_, _) => { selectedTeamId = id; Build(); };
            AutomationProperties.SetAutomationId(button, "teamRow");
            AutomationProperties.SetName(button, TeamsModel.DisplayName(team));
            AutomationSelection.Set(button, team.Id == selectedTeamId);
            rows.Add(button);
        }
        rows.Add(new Border { Height = 1, Background = Form.Brush("NkBorderSubtleBrush") });

        Button? create = null, join = null;
        var nameField = Form.Field("New team name", newTeamName, v => { newTeamName = v; create!.IsEnabled = !working && v.Trim().Length > 0; }, "newTeamName");
        create = Form.Button("Create Team", () => _ = Run(async () =>
        {
            var team = await teams.Create(newTeamName);
            newTeamName = "";
            selectedTeamId = team.Id;
            notice = null;
        }), "createTeam", "NkChipButtonStyle");
        create.IsEnabled = newTeamName.Trim().Length > 0;
        rows.Add(FieldRow(nameField, create));

        var hint = Form.Note("That is not a team invite link. It looks like …/team-invite#…");
        hint.Visibility = Visibility.Collapsed;
        var linkField = Form.Field("Paste an invite link", joinLink, v =>
        {
            joinLink = v;
            var isInvite = ShareLink.KindOf(v) == ShareLink.Kind.TeamInvite;
            join!.IsEnabled = !working && isInvite;
            hint.Visibility = v.Length > 0 && !isInvite ? Visibility.Visible : Visibility.Collapsed;
        }, "inviteLink");
        join = Form.Button("Join", () => _ = Run(async () =>
        {
            var teamId = await teams.Accept(joinLink);
            joinLink = "";
            selectedTeamId = teamId;
            notice = teams.Team(teamId)?.Pending == false
                ? "You joined the team."
                : "You accepted the invite. The team’s vault arrives once an admin’s NetKitty is online to hand over the key.";
        }), "joinTeam", "NkChipButtonStyle");
        join.IsEnabled = ShareLink.KindOf(joinLink) == ShareLink.Kind.TeamInvite;
        rows.Add(FieldRow(linkField, join));
        rows.Add(hint);
        if (notice is not null) rows.Add(Form.Note(notice));
        var errorLine = Form.Error();
        Form.SetError(errorLine, error);
        rows.Add(errorLine);
        return SettingsCards.Card("Your teams", null, rows.ToArray());
    }

    static Grid FieldRow(FrameworkElement field, FrameworkElement button)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(button, 1);
        grid.Children.Add(field);
        grid.Children.Add(button);
        return grid;
    }

    async Task Run(Func<Task> action)
    {
        working = true;
        try
        {
            await action();
            error = null;
        }
        catch (Exception e)
        {
            error = e.DisplayMessage();
        }
        finally
        {
            working = false;
            Build();
        }
    }
}

/// One team: its members, open invites, a new invite, and leaving or deleting.
sealed class TeamDetail : UserControl
{
    public TeamRecord Team { get; }
    readonly TeamsModel teams;
    readonly Action onGone;
    readonly StackPanel body = new() { Spacing = 12 };
    IReadOnlyList<TeamMemberRecord> members = [];
    IReadOnlyList<TeamInviteRecord> invites = [];
    bool loading = true;
    string inviteEmail = "";
    TeamRoleKind inviteRole = TeamRoleKind.Member;
    string? issuedLink;
    string? error;

    string TeamName => TeamsModel.DisplayName(Team);
    bool CanManage => Team.Role.CanManageMembers() && !Team.Pending;

    public TeamDetail(TeamsModel teams, TeamRecord team, Action onGone)
    {
        this.teams = teams;
        Team = team;
        this.onGone = onGone;
        Content = body;
        Build();
        _ = Load();
    }

    async Task Load()
    {
        try
        {
            members = await teams.Members(Team.Id);
            invites = CanManage ? await teams.Invites(Team.Id) : [];
            error = null;
        }
        catch (Exception e)
        {
            error = e.DisplayMessage();
        }
        loading = false;
        Build();
    }

    void Build()
    {
        body.Children.Clear();
        var rows = new List<UIElement>();
        if (Team.RotationDue)
            rows.Add(Form.Note("The team key is due to change after someone left. An admin’s NetKitty does this on its next team sync."));
        if (loading) rows.Add(new ProgressRing { IsActive = true, Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Left });
        foreach (var member in members) rows.Add(MemberRow(member));
        if (invites.Count > 0)
        {
            rows.Add(Form.Header("Open invites"));
            foreach (var invite in invites)
            {
                var revoke = CanManage
                    ? Form.Button("Revoke", () => _ = Run(async () =>
                    {
                        await teams.RevokeInvite(Team.Id, invite.Id);
                        invites = await teams.Invites(Team.Id);
                    }), "revokeInvite", "NkDangerButtonStyle")
                    : null;
                rows.Add(SettingsCards.Row(invite.Email, $"{invite.Role.Title()} · expires {DateText(invite.ExpiresAt)}", revoke));
            }
        }
        var errorLine = Form.Error();
        Form.SetError(errorLine, error);
        rows.Add(errorLine);
        body.Children.Add(SettingsCards.Card(TeamName, null, rows.ToArray()));
        if (CanManage) body.Children.Add(InviteCard());
        body.Children.Add(Team.Role == TeamRoleKind.Owner
            ? SettingsCards.Card("Delete the team", null, SettingsCards.Row("Delete the team and its vault", "For every member. It can’t be undone.",
                Form.Button("Delete Team…", () => _ = Confirm($"Delete {TeamName}?", "This deletes the team and its vault for every member. It can’t be undone.", "Delete",
                    async () => { await teams.Delete(Team.Id); onGone(); }), "deleteTeam", "NkDangerButtonStyle")))
            : SettingsCards.Card("Leave the team", null, SettingsCards.Row("Leave this team", "Its vault is removed from this PC.",
                Form.Button("Leave Team…", () => _ = Confirm($"Leave {TeamName}?", "The team’s vault is removed from this PC. To come back you need a new invite.", "Leave",
                    async () => { await teams.Leave(Team.Id); onGone(); }), "leaveTeam", "NkDangerButtonStyle"))));
    }

    UIElement MemberRow(TeamMemberRecord member)
    {
        var detail = member.StateLine() + (member.Pending ? "" : $" · key {member.PublicKey[..Math.Min(10, member.PublicKey.Length)]}…");
        UIElement control;
        var mine = Team.Role;
        if (CanManage && mine.CanManage(member.Role))
        {
            var flyout = new MenuFlyout();
            foreach (var role in TeamRoles.Assignable.Where(r => mine.CanManage(r)))
            {
                var item = new ToggleMenuFlyoutItem { Text = role.Title(), IsChecked = role == member.Role };
                item.Click += (_, _) => _ = Run(async () =>
                {
                    await teams.SetRole(Team.Id, member, role);
                    members = await teams.Members(Team.Id);
                });
                flyout.Items.Add(item);
            }
            flyout.Items.Add(new MenuFlyoutSeparator());
            var remove = new MenuFlyoutItem { Text = "Remove from Team…", Foreground = Form.Brush("NkAccentDangerBrush") };
            remove.Click += (_, _) => _ = Confirm($"Remove {member.Email}?",
                "The team key changes and every item is sealed again, so they can’t read anything added or edited from now on. They keep whatever they already synced, including passwords and keys. Change those if it matters.",
                "Remove", async () =>
                {
                    await teams.Remove(Team.Id, member);
                    members = await teams.Members(Team.Id);
                });
            flyout.Items.Add(remove);
            var button = new DropDownButton { Content = member.Role.Title(), Flyout = flyout };
            AutomationProperties.SetAutomationId(button, "memberRole");
            AutomationProperties.SetName(button, $"Role of {member.Email}");
            control = button;
        }
        else
        {
            control = Form.Note(member.Role.Title());
        }
        return SettingsCards.Row(member.Email, detail, control);
    }

    UIElement InviteCard()
    {
        var email = Form.Field("Email address", inviteEmail, v => inviteEmail = v, "inviteEmail");
        var role = new ComboBox { Style = Form.Style("NkComboBoxStyle"), HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var r in TeamRoles.Assignable) role.Items.Add(new ComboBoxItem { Content = $"{r.Title()}: {r.Summary()}", Tag = r });
        role.SelectedIndex = TeamRoles.Assignable.ToList().IndexOf(inviteRole);
        role.SelectionChanged += (_, _) => { if (role.SelectedItem is ComboBoxItem { Tag: TeamRoleKind r }) inviteRole = r; };
        AutomationProperties.SetName(role, "Role");
        AutomationProperties.SetAutomationId(role, "inviteRole");
        var rows = new List<UIElement>
        {
            email, role,
            Form.Primary("Create Link", () => _ = Run(async () =>
            {
                issuedLink = await teams.Invite(Team.Id, inviteEmail, inviteRole);
                inviteEmail = "";
                invites = await teams.Invites(Team.Id);
            }), "createInvite"),
        };
        if (issuedLink is { } link)
        {
            rows.Add(Form.SecretRow("Invite link", link, "issuedInvite"));
            rows.Add(Form.Note("No email is sent. Send this link yourself, privately: a direct message or in person, not through anything the NetKitty server runs. It holds the secret that proves the invitee’s key, so whoever has it first can join in their place. It works once, for 7 days."));
        }
        else
        {
            rows.Add(Form.Note("You get a link to send. They sign in with that email address, paste it in Teams, and get the team’s vault once your NetKitty confirms them."));
        }
        return SettingsCards.Card("Invite someone", null, rows.ToArray());
    }

    static string DateText(string iso) =>
        DateTimeOffset.TryParse(iso, out var at) ? at.LocalDateTime.ToString("d MMM yyyy") : iso;

    async Task Confirm(string title, string message, string confirm, Func<Task> action)
    {
        if (await Dialogs.Confirm(XamlRoot, title, message, confirm)) await Run(action);
    }

    async Task Run(Func<Task> action)
    {
        try
        {
            await action();
            error = null;
        }
        catch (Exception e)
        {
            error = e.DisplayMessage();
        }
        Build();
    }
}

/// Team sync refused a change: a key or a member that failed its check. That can mean the
/// server is misbehaving, so it stays until dismissed. The vault area may show it too.
public static class RefusalBanner
{
    public static Border Make(TeamsModel teams)
    {
        var lines = new StackPanel { Spacing = 2 };
        lines.Children.Add(Form.Header("Team sync refused a change"));
        foreach (var refusal in teams.Refusals.Take(3)) lines.Children.Add(Form.Note($"{teams.TeamName(refusal)}: {refusal.Reason}"));
        if (teams.Refusals.Count > 3) lines.Children.Add(Form.Note($"and {teams.Refusals.Count - 3} more"));
        lines.Children.Add(Form.Note("NetKitty kept your vault as it was. A key or member that fails its check can mean the server is misbehaving; ask your team admin before trusting new members."));
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new FontIcon { Glyph = "", FontSize = 18, Foreground = Form.Brush("NkAccentWarningBrush"), VerticalAlignment = VerticalAlignment.Top };
        var dismiss = Form.Button("Dismiss", teams.DismissRefusals, "dismissRefusals", "NkChipButtonStyle");
        dismiss.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(lines, 1);
        Grid.SetColumn(dismiss, 2);
        grid.Children.Add(icon);
        grid.Children.Add(lines);
        grid.Children.Add(dismiss);
        var banner = new Border
        {
            Padding = new Thickness(12), CornerRadius = (CornerRadius)Application.Current.Resources["NkCornerLg"],
            BorderBrush = Form.Brush("NkAccentWarningBrush"), BorderThickness = new Thickness(1),
            Background = Form.Brush("NkBgSurfaceBrush"), Child = grid,
        };
        AutomationProperties.SetAutomationId(banner, "teamRefusals");
        return banner;
    }
}
