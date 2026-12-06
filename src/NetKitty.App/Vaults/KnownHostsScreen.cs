using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Vault;

namespace NetKitty.App.Vaults;

/// Vaults → Known Hosts: the host keys this vault trusts, and importing a `known_hosts` file the
/// user picks.
sealed class KnownHostsScreen : ScreenBase
{
    public KnownHostsScreen(VaultContext context) : base(context)
    {
        SetToolbar(Nk.Toolbar(Nk.GlyphImport, "Import known_hosts…", Import, "importKnownHosts"), "Search known hosts", "knownHostsSearch");
    }

    VaultLayout CardLayout => Layout(VaultViewSection.KnownHosts);

    protected override IEnumerable<UIElement?> Build()
    {
        SetTrailing(new ViewControls(VaultViewSection.KnownHosts, C.Preferences, "knownHosts", Refresh));
        if (C.Vault.KnownHosts.Count == 0)
        {
            yield return Nk.EmptyState(Nk.GlyphShield, "No known hosts yet",
                "When you connect to a host and trust its key, it shows up here. You can also import a known_hosts file.",
                Nk.Neutral("Import known_hosts…", Import, "emptyImportKnownHosts"));
            yield break;
        }
        var known = KnownHostListing.Filter(C.Vault.KnownHosts, Query, Sort(VaultViewSection.KnownHosts));
        if (known.Count == 0)
        {
            yield return Nk.EmptyState(Nk.GlyphSearch, "No known hosts match", "Try another host, port, key type or fingerprint.");
            yield break;
        }
        var grid = CardGrid.Make(CardLayout);
        foreach (var record in known)
        {
            var card = new VaultCard(CardLayout, Nk.SymbolBadge(Nk.GlyphShield), KnownHostListing.Title(record),
                KnownHostListing.Subtitle(record), "knownHostCard", detail: KnownHostListing.FirstSeen(record),
                isSelected: C.Inspector.OpenKey == "known:" + record.Id, showsEdit: false, locked: record.ReadOnly);
            card.Selected += () => Inspect(record);
            card.ContextFlyout = Nk.Menu(
                Nk.Item("Copy Fingerprint", () => Nk.CopyText(record.FingerprintSha256), Nk.GlyphCopy),
                Nk.Separator(),
                Nk.Item("Forget…", () => Forget(record), Nk.GlyphDelete, !record.ReadOnly, danger: true));
            grid.Children.Add(card);
        }
        foreach (var e in Block("Known Hosts", grid, true)) yield return e;
    }

    void Inspect(KnownHostRecord record)
    {
        var panel = new InspectorPanel("Known Host", () => C.Inspector.Close(),
            Nk.Menu(Nk.Item("Forget Host", () => Forget(record), Nk.GlyphDelete, !record.ReadOnly, danger: true)));
        panel.SetContent(
            InspectorPanel.Section(null,
                Nk.Columns("auto,*", Nk.SymbolBadge(Nk.GlyphShield, size: Nk.FieldHeight), Nk.Text(KnownHostListing.Title(record), Nk.FontTitle, semibold: true)),
                Fields.Detail("First seen", KnownHostListing.FirstSeen(record))),
            InspectorPanel.Section("Key",
                Fields.Detail("Type", record.Algorithm),
                Nk.Caption("Fingerprint"),
                Nk.Text(record.FingerprintSha256, Nk.FontCaption, "NkTextSecondaryBrush", wrap: true, mono: true, select: true),
                Nk.Caption("Compare it with the server’s own: ssh-keygen -lf on its host key.", "NkTextTertiaryBrush")));
        var forget = Nk.Neutral("Forget Host", () => Forget(record), "forgetKnownHost", wide: true, danger: true);
        forget.IsEnabled = !record.ReadOnly;
        panel.SetFooter(forget);
        C.Inspector.Open("known:" + record.Id, panel);
    }

    async void Forget(KnownHostRecord record)
    {
        if (!await Dialogs.Confirm(C.Root, "Forget this host?", "Next time you connect, you’ll have to verify its key again.", "Forget")) return;
        if (C.Inspector.OpenKey == "known:" + record.Id) C.Inspector.Close();
        C.Run(() => C.Vault.Delete(record.ItemId()));
    }

    async void Import()
    {
        try { await KnownHostsImportDialog.Run(C); }
        catch (Exception error) { await Dialogs.Inform(C.Root, "Import failed", ErrorText.Display(error)); }
    }
}

/// Picks a `known_hosts` file, shows each key with what the vault already trusts for it, and
/// trusts the ticked ones. Replacing a key the vault trusts stays the explicit step it is when
/// connecting.
static class KnownHostsImportDialog
{
    public static async Task Run(VaultContext c)
    {
        if (await FilePicker.ChooseText(c.Root, ChosenFile.ListLimit) is not { } file) return;
        var review = new KnownHostsReview(c.Vault.ParseKnownHosts(file.Text), c.Vault.KnownHosts);
        var list = Nk.Column(2);
        CheckBox? all = null;
        all = Fields.Check("Choose all", review.AllChosen, on => { review.ChooseAll(on); Draw(); }, "knownHostsAll", review.Rows.Count > 0);
        void Draw()
        {
            list.Children.Clear();
            foreach (var row in review.Rows)
            {
                var id = row.Id;
                var check = Fields.Check("", review.Chosen.Contains(id), _ => review.Toggle(id), "knownHostRow");
                var lines = Nk.Column(1,
                    Nk.Text($"{row.Title} · {row.TypeName}"),
                    Nk.Text(row.Entry.FingerprintSha256, Nk.FontMicro, "NkTextSecondaryBrush", mono: true));
                switch (row.Status)
                {
                    case KnownHostsReview.RowStatus.Trusted:
                        lines.Children.Add(Nk.Caption("Already trusted.", "NkTextTertiaryBrush"));
                        break;
                    case KnownHostsReview.RowStatus.Conflict:
                        lines.Children.Add(Nk.Notice($"The vault trusts another key for this host: {row.TrustedFingerprint}. Import keeps that one.", "NkAccentWarningBrush"));
                        break;
                }
                if (row.Entry.Hashed) lines.Children.Add(Nk.Caption("Hashed name, matched to a saved host.", "NkTextTertiaryBrush"));
                list.Children.Add(Nk.Columns("auto,*", check, lines));
            }
            if (all is not null) all.IsChecked = review.AllChosen;
        }
        Draw();
        var content = Nk.Column(Nk.SpaceSm,
            Nk.Text(review.Headline, wrap: true).Id("knownHostsHeadline"),
            all,
            new ScrollViewer { Content = list, MaxHeight = 380 });
        var dialog = Dialogs.Make(c.Root, $"Import {file.Name}", content, "Import Chosen");
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var summary = new KnownHostsImportSummary(c.Vault.ImportKnownHosts(review.ChosenEntries));
        await Dialogs.Inform(c.Root, "known_hosts imported", string.Join("\n", new[] { summary.Headline }.Concat(summary.Details)));
    }
}
