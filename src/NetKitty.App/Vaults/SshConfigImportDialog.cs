using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Import;
using NetKitty.Logic.Vault;

namespace NetKitty.App.Vaults;

/// Import from SSH Config: the user picks the config file, reviews the hosts it suggests, and
/// imports the ticked ones. Nothing is read before the pick; the key files the config names
/// are read only if the user leaves that box ticked.
static class SshConfigImportDialog
{
    public static async Task Run(VaultContext c)
    {
        if (await FilePicker.ChooseText(c.Root, ChosenFile.ListLimit) is not { } file) return;
        var parse = NetkittyFfiMethods.ParseSshConfig(file.Text);
        var home = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
        var localUser = System.Environment.UserName;
        var importer = new SshConfigImporter(c.Vault, home, localUser, path => ChosenFile.ReadText(path, ChosenFile.KeyLimit));
        var review = new SshConfigReview(parse, importer.SavedHosts(), localUser);
        var importKeys = true;

        var list = Nk.Column(4);
        CheckBox? all = null;
        void Draw()
        {
            list.Children.Clear();
            var needed = review.NeededAsJumps;
            foreach (var row in review.Rows)
            {
                var s = row.Suggestion;
                var alias = row.Id;
                var check = Fields.Check("", review.Chosen.Contains(alias) || needed.Contains(alias),
                    _ => { review.Toggle(alias); Draw(); }, "sshConfigRow", enabled: !row.Exists && !needed.Contains(alias));
                var lines = Nk.Column(1, Nk.Text(UntrustedText.SingleLine(s.Alias, 200)),
                    Nk.Text(SshConfigText.Target(s), Nk.FontCaption, "NkTextSecondaryBrush"));
                var extras = new List<string?> { SshConfigText.Jumps(s.JumpHosts), SshConfigText.Keys(s.IdentityFiles) is { } keys ? "keys " + keys : null };
                extras.AddRange(s.Forwards.Select(SshConfigText.Forward));
                if (s.AgentForwarding) extras.Add("agent forwarding");
                var extra = string.Join(" · ", extras.Where(e => e is not null));
                if (extra.Length > 0) lines.Children.Add(Nk.Caption(extra, "NkTextTertiaryBrush"));
                if (row.Exists) lines.Children.Add(Nk.Caption("Already in your vault.", "NkTextTertiaryBrush"));
                else if (needed.Contains(alias)) lines.Children.Add(Nk.Caption("Comes along as a jump host.", "NkTextTertiaryBrush"));
                foreach (var note in s.Notes) lines.Children.Add(Nk.Caption("Left out: " + note, "NkAccentWarningBrush"));
                list.Children.Add(Nk.Columns("auto,*", check, lines));
            }
            if (all is not null) all.IsChecked = review.AllChosen;
        }
        all = Fields.Check("Choose all", review.AllChosen, on => { review.ChooseAll(on); Draw(); }, "sshConfigAll", review.Rows.Any(r => !r.Exists));
        Draw();
        var keysBox = Fields.Check("Also import the key files each host names, and their -cert.pub", importKeys, on => importKeys = on, "sshConfigImportKeys");
        var content = Nk.Column(Nk.SpaceSm,
            Nk.Text(review.Headline, wrap: true).Id("sshConfigHeadline"),
            all,
            new ScrollViewer { Content = list, MaxHeight = 360 },
            keysBox,
            Nk.Caption("Include lines are not followed. Keys with a passphrase are left for you to import in Keychain.", "NkTextTertiaryBrush"));
        var dialog = Dialogs.Make(c.Root, $"Import {file.Name}", content, "Import");
        dialog.MinWidth = 560;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var run = new SshConfigImporter(c.Vault, home, localUser, path => ChosenFile.ReadText(path, ChosenFile.KeyLimit), importKeys);
        var report = await run.Run(review.Plan);
        var lines2 = new List<string> { report.Headline };
        lines2.AddRange(report.Details);
        lines2.AddRange(report.Problems);
        await Dialogs.Inform(c.Root, "SSH config imported", string.Join("\n", lines2));
    }
}
