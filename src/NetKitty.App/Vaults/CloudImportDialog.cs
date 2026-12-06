using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NetKitty.Logic.Cloud;
using NetKitty.Logic.Vault;

namespace NetKitty.App.Vaults;

/// Cloud Import: accounts on the left, the chosen account's machines on the right. Credentials
/// go to the secret store; each listing also brings imported hosts' addresses up to date.
static class CloudImportDialog
{
    public static async void Show(VaultContext c)
    {
        var model = new CloudImportModel(c.App.CloudAccounts, new CloudHttp());
        var left = new Border { Width = 200 };
        var right = new Border { MinWidth = 440 };
        var layout = Nk.Columns("auto,1,*", left, Nk.Divider(vertical: true), right);
        layout.ColumnSpacing = Nk.SpaceMd;
        layout.Height = 460;
        var dialog = Dialogs.Make(c.Root, "Cloud Import", layout, null, "Done");
        CloudAccountForm? adding = model.Accounts.Count == 0 ? new CloudAccountForm() : null;

        void Draw()
        {
            var accounts = Nk.Column(2);
            foreach (var account in model.Accounts)
            {
                var selected = account.Id == model.SelectedId && adding is null;
                var button = new Button
                {
                    Content = Nk.Column(1, Nk.Text(account.Name), Nk.Text(account.Detail, Nk.FontCaption, "NkTextSecondaryBrush")),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = selected ? Nk.B("NkBgSelectedBrush") : Nk.Transparent,
                    BorderThickness = Nk.T(0),
                    CornerRadius = new CornerRadius(Nk.RadiusMd),
                }.Id("cloudAccount");
                button.Click += (_, _) => { adding = null; model.SelectedId = account.Id; Draw(); _ = List(); };
                button.ContextFlyout = Nk.Menu(Nk.Item("Remove Account", () => { model.Remove(account.Id); Draw(); }, Nk.GlyphDelete, danger: true));
                accounts.Children.Add(button);
            }
            accounts.Children.Add(Nk.Link("Add Account…", () => { adding = new CloudAccountForm(); Draw(); }, "cloudAddAccount"));
            left.Child = new ScrollViewer { Content = accounts };
            right.Child = adding is not null ? AddForm() : Machines();
        }

        async Task List()
        {
            await model.Load(c.Vault);
            Draw();
        }

        UIElement AddForm()
        {
            var form = adding!;
            var picker = new Segmented<CloudProvider>(Enum.GetValues<CloudProvider>().Select(p => (p, p.Title())), form.Provider, "cloudProvider");
            picker.Changed += p => { adding = form with { Provider = p }; Draw(); };
            var fields = new List<UIElement?>
            {
                picker,
                Fields.Text(null, "Name, such as Production", form.Name, v => adding = adding! with { Name = v }, "cloudName", "Name"),
            };
            switch (form.Provider)
            {
                case CloudProvider.Aws:
                    fields.Add(Fields.Text(Nk.GlyphKey, "Access key ID", form.AccessKeyId, v => adding = adding! with { AccessKeyId = v }, "cloudAccessKey"));
                    fields.Add(Fields.Secret(Nk.GlyphLock, "Secret access key", form.SecretAccessKey, v => adding = adding! with { SecretAccessKey = v }, "cloudSecretKey"));
                    fields.Add(Fields.Text(Nk.GlyphGlobe, "Regions, such as eu-west-1, us-east-1", form.Regions, v => adding = adding! with { Regions = v }, "cloudRegions", "Regions"));
                    fields.Add(Nk.Caption("Use a key with ec2:DescribeInstances and ec2:DescribeImages only.", "NkTextTertiaryBrush"));
                    break;
                case CloudProvider.DigitalOcean:
                    fields.Add(Fields.Secret(Nk.GlyphKey, "Personal access token (read)", form.Token, v => adding = adding! with { Token = v }, "cloudToken"));
                    break;
                default:
                    fields.Add(Fields.Text(null, "Tenant ID or domain", form.TenantId, v => adding = adding! with { TenantId = v }, "cloudTenant"));
                    fields.Add(Fields.Text(null, "Client ID", form.ClientId, v => adding = adding! with { ClientId = v }, "cloudClient"));
                    fields.Add(Fields.Secret(Nk.GlyphLock, "Client secret", form.ClientSecret, v => adding = adding! with { ClientSecret = v }, "cloudClientSecret"));
                    fields.Add(Fields.Text(null, "Subscription ID", form.SubscriptionId, v => adding = adding! with { SubscriptionId = v }, "cloudSubscription"));
                    fields.Add(Nk.Caption("The service principal needs the Reader role on the subscription.", "NkTextTertiaryBrush"));
                    break;
            }
            fields.Add(Nk.Caption("Credentials are kept in Windows Credential Manager on this PC and never sync.", "NkTextTertiaryBrush"));
            if (model.Error is { } error) fields.Add(Nk.Notice(error, "NkAccentDangerBrush"));
            var buttons = Nk.Row(Nk.SpaceSm, Nk.Primary("Save Account", () =>
            {
                if (model.Add(adding!))
                {
                    adding = null;
                    Draw();
                    _ = List();
                }
                else Draw();
            }, "cloudSaveAccount"));
            if (model.Accounts.Count > 0) buttons.Children.Add(Nk.Neutral("Cancel", () => { adding = null; model.Error = null; Draw(); }, "cloudCancelAccount"));
            fields.Add(buttons);
            return new ScrollViewer { Content = Nk.Column(Nk.SpaceSm, fields.Where(f => f is not null).ToArray()!) };
        }

        UIElement Machines()
        {
            if (model.Selected is not { } account) return Nk.Caption("Add an account to list its machines.");
            var column = Nk.Column(Nk.SpaceSm);
            var toggle = Fields.Toggle(Nk.GlyphConnect, "Use private addresses", account.UsePrivateAddress,
                v => { model.SetUsePrivateAddress(v, c.Vault); Draw(); }, "cloudPrivate",
                "For a VPN or a bastion inside the network.");
            column.Children.Add(Nk.Columns("*,auto", Nk.Text(account.Name, Nk.FontTitle, semibold: true),
                Nk.Neutral(model.IsLoading ? "Listing…" : "Refresh", () => _ = List(), "cloudRefresh")));
            column.Children.Add(toggle);
            if (model.IsLoading) column.Children.Add(new ProgressBar { IsIndeterminate = true });
            if (model.Error is { } error) column.Children.Add(Nk.Notice(error, "NkAccentDangerBrush").Id("cloudError"));
            if (model.Status is { } status) column.Children.Add(Nk.Caption(status).Id("cloudStatus"));
            var list = Nk.Column(2);
            foreach (var instance in model.Instances)
            {
                var id = instance.Id;
                var imported = model.ImportedIds.Contains(id);
                var check = Fields.Check("", model.Chosen.Contains(id) && model.CanChoose(instance), _ => { model.Toggle(id); Draw(); },
                    "cloudInstance", model.CanChoose(instance));
                var address = instance.Address(account.UsePrivateAddress) ?? "no address";
                var details = string.Join(" · ", new[] { address, instance.Region, instance.State, instance.Username }.Where(s => !string.IsNullOrEmpty(s)));
                var lines = Nk.Column(1, Nk.Text(instance.Label), Nk.Text(details, Nk.FontCaption, "NkTextSecondaryBrush"));
                if (imported) lines.Children.Add(Nk.Caption("Imported.", "NkTextTertiaryBrush"));
                else if (instance.IsWindows) lines.Children.Add(Nk.Caption("Windows. Connect with SSH only if it runs an SSH server.", "NkTextTertiaryBrush"));
                list.Children.Add(Nk.Columns("auto,*", check, lines));
            }
            if (model.Instances.Count == 0 && !model.IsLoading && model.Error is null)
                list.Children.Add(Nk.Caption("Refresh to list this account’s machines."));
            column.Children.Add(new ScrollViewer { Content = list, MaxHeight = 280 });
            var import = Nk.Primary($"Import {model.ChosenCount}", () => { model.ImportChosen(c.Vault); Draw(); }, "cloudImport");
            import.IsEnabled = model.ChosenCount > 0;
            column.Children.Add(import);
            return column;
        }

        Draw();
        if (model.Selected is not null && adding is null) _ = List();
        if (c.Root is not null) await dialog.ShowAsync();
    }
}
