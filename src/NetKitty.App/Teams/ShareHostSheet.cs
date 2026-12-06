using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NetKitty.App.Settings;
using NetKitty.App.Shell;
using NetKitty.Core.Ffi;
using NetKitty.Logic.App;
using NetKitty.Logic.Teams;

namespace NetKitty.App.Teams;

/// Share to Team: pick a team, choose whether the credentials go too, and copy the host into
/// the team's vault. As ShareHostSheet on the Mac. The vault area opens it through
/// `ShareHostSheet.Present` (its `VaultHooks.ShareHost`).
public sealed class ShareHostSheet : UserControl, ISheetContent
{
    readonly AppModel app;
    readonly HostRecord host;
    readonly StackPanel body = new() { Spacing = 12 };
    readonly StackPanel buttons = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
    string? teamId;
    bool withCredentials;
    bool working;
    string? error;
    string? done;

    /// Opens the sheet over the main window.
    public static void Present(AppModel app, HostRecord host) => App.MainWindow?.Sheets.Show(new ShareHostSheet(app, host), 520);

    public ShareHostSheet(AppModel app, HostRecord host)
    {
        this.app = app;
        this.host = host;
        AutomationProperties.SetAutomationId(this, "shareHostSheet");
        Content = Form.Stack(16,
            Form.Title("Share to Team"),
            Form.Note($"A copy of {host.Label} goes into the team’s vault. Edits to that copy reach everyone in the team."),
            body, buttons);
        Build();
        _ = Load();
    }

    async Task Load()
    {
        if (!app.Teams.IsAvailable) await app.Teams.Refresh();
        teamId ??= app.Teams.WritableTeams.FirstOrDefault()?.Id;
        Build();
    }

    void Close() => Sheets.For(this)?.Close(this);

    void Build()
    {
        body.Children.Clear();
        buttons.Children.Clear();
        var teams = app.Teams.WritableTeams;
        buttons.Children.Add(Form.Button(done is null ? "Cancel" : "Done", Close, "sheetCancel"));
        if (app.Teams.UnavailableMessage is { } message)
        {
            body.Children.Add(Form.Text(message));
            return;
        }
        if (app.Teams.Availability == TeamsAvailability.Checking && teams.Count == 0)
        {
            body.Children.Add(new ProgressRing { IsActive = true, Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Left });
            return;
        }
        if (teams.Count == 0)
        {
            body.Children.Add(Form.Text("You are not in a team you can add hosts to. Create one, or ask for the Member role, in Teams."));
            body.Children.Add(Form.Button("Open Teams…", () => { Close(); App.ShowSettings("Teams"); }, "openTeams", "NkChipButtonStyle"));
            return;
        }
        if (done is not null)
        {
            body.Children.Add(Form.Row(8,
                new FontIcon { Glyph = "", Foreground = Form.Brush("NkAccentSuccessBrush") },
                Form.Text(done)));
            return;
        }
        body.Children.Add(Form.Header("Team"));
        foreach (var team in teams)
        {
            var radio = new RadioButton
            {
                GroupName = "shareTeam", IsChecked = team.Id == teamId,
                Content = $"{TeamsModel.DisplayName(team)}  ·  {team.Role.Title()}",
            };
            var id = team.Id;
            radio.Checked += (_, _) => teamId = id;
            AutomationProperties.SetAutomationId(radio, "shareTeam");
            body.Children.Add(radio);
        }
        var note = Form.Note(CredentialsText());
        body.Children.Add(SettingsCards.Row("Share credentials too", null,
            SettingsCards.Switch(withCredentials, v => { withCredentials = v; note.Text = CredentialsText(); }, "Share credentials too", "shareWithCredentials")));
        body.Children.Add(note);
        body.Children.Add(Form.Note("Groups, jump hosts and the startup snippet stay behind, because the team can’t see your vault."));
        var errorLine = Form.Error();
        Form.SetError(errorLine, error);
        body.Children.Add(errorLine);
        var share = Form.Primary(working ? "Sharing…" : "Share", () => _ = Share(), "shareHostConfirm");
        share.IsEnabled = !working && teamId is not null;
        buttons.Children.Add(share);
    }

    string CredentialsText() => withCredentials
        ? "The password and SSH key go with the host. Everyone in the team can use them, and anyone removed later keeps what they already synced."
        : "Only the address and username go. Each person signs in with their own password or key.";

    async Task Share()
    {
        if (teamId is not { } id || host.Id is not { } hostId) return;
        working = true;
        error = null;
        Build();
        try
        {
            await app.Teams.Share(hostId, id, withCredentials);
            var name = app.Teams.Team(id) is { } team ? TeamsModel.DisplayName(team) : "the team";
            done = $"{host.Label} is now in {name}’s vault" + (withCredentials ? ", with its credentials." : ", without credentials.");
        }
        catch (Exception e)
        {
            error = e.DisplayMessage();
        }
        working = false;
        Build();
    }
}
