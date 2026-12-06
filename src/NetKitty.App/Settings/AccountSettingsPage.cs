using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NetKitty.App.Shell;
using NetKitty.Logic.App;
using NetKitty.Logic.Settings;

namespace NetKitty.App.Settings;

/// Settings → Account: the account and its devices, sign-in, sync, the server, and this PC.
public sealed class AccountSettingsPage : UserControl, IDisposable
{
    readonly AppModel app;
    readonly AccountSettingsModel model;
    readonly StackPanel page = new() { Spacing = 16 };
    readonly TextBlock error = Form.Error();
    string shape = "";

    public AccountSettingsPage(AppModel app)
    {
        this.app = app;
        model = new AccountSettingsModel(app);
        Content = page;
        app.PropertyChanged += OnChanged;
        app.Sync.PropertyChanged += OnChanged;
        model.PropertyChanged += OnChanged;
        model.Devices.CollectionChanged += (_, _) => Build(force: true);
        Build(force: true);
        _ = model.Load();
    }

    public void Dispose()
    {
        app.PropertyChanged -= OnChanged;
        app.Sync.PropertyChanged -= OnChanged;
        model.PropertyChanged -= OnChanged;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => DispatcherQueue.TryEnqueue(() =>
    {
        if (sender == app && e.PropertyName is nameof(AppModel.Status) or nameof(AppModel.Phase)) _ = model.Load();
        Build();
    });

    string Shape() => $"{model.Shows}:{model.HasVault}:{model.Account?.Id}:{model.Account?.EmailVerified}:{app.Status?.Email}:{SyncStatusText.Line(app)}:{app.Sync.IntegrityWarning}:{app.Sync.LiveState}";

    void Build(bool force = false)
    {
        Form.SetError(error, model.Error);
        if (!force && Shape() == shape) return;
        shape = Shape();
        page.Children.Clear();
        switch (model.Shows)
        {
            case AccountSettingsModel.State.NeedsUnlock:
                page.Children.Add(SettingsCards.Card("Account", null, Form.Text("Unlock NetKitty to manage your account.")));
                break;
            case AccountSettingsModel.State.SignedIn:
                page.Children.Add(AccountCard());
                page.Children.Add(SyncCard());
                if (model.Devices.Count > 0) page.Children.Add(DevicesCard());
                page.Children.Add(SettingsCards.Card("Sign-in", null,
                    SettingsCards.Row("Password", null, Form.Button("Change…", () => Present(new ChangePasswordFlow(app)), "changePassword")),
                    SettingsCards.Row("This PC", "The vault stays here and keeps working offline.",
                        Form.Button("Sign Out…", () => _ = Ask("Sign out of NetKitty?", AccountTexts.SignOutText, "Sign Out", model.SignOut), "signOut")),
                    SettingsCards.Row("Leave the account", "Keep the vault on this PC without the account.",
                        Form.Button("Leave…", () => _ = Ask("Keep the vault and leave this account?", AccountTexts.LeaveExplanation, "Keep Vault and Leave Account", model.Leave), "leaveAccount"))));
                page.Children.Add(SettingsCards.Card("Secret key",
                    "Only for an account that stopped using a secret key on another device. A key held here is always used when signing in.",
                    SettingsCards.Row("Forget the secret key on this PC", null,
                        Form.Button("Forget…", () => _ = Ask("Forget the secret key on this PC?", AccountTexts.ForgetKeyText, "Forget Secret Key", model.ForgetSecretKey), "forgetSecretKey"))));
                page.Children.Add(SettingsCards.Card("Danger zone", null,
                    SettingsCards.Row("Delete the account", "Removes it from the server for every device.",
                        Form.Button("Delete Account…", () => Sheets.For(this)?.Show(new DeleteAccountSheet(model), 440), "deleteAccount", "NkDangerButtonStyle"))));
                break;
            default:
                var actions = Form.Row(8,
                    Form.Primary("Sign In…", () => Present(new SignInFlow(app)), "signIn"),
                    Form.Button("Create Account…", () => Present(new RegisterFlow(app)), "createAccount"),
                    Form.Button("Recover…", () => Present(new RecoveryFlow(app)), "recoverAccount"));
                foreach (var child in actions.Children) ((Control)child).IsEnabled = !app.IsLocked;
                page.Children.Add(SettingsCards.Card("Account", null,
                    new TextBlock { Text = "Sign in to sync this vault across your devices. It stays encrypted.", Style = Form.Style("NkBodyTextStyle"), Foreground = Form.Brush("NkTextSecondaryBrush"), TextWrapping = TextWrapping.Wrap },
                    actions));
                page.Children.Add(SettingsCards.Card("Sync server", null, new ServerFields(app, inSettings: true)));
                break;
        }
        if (model.HasVault)
            page.Children.Add(SettingsCards.Card("This PC", null,
                SettingsCards.Row("Remove the vault from this PC", "It stays on your other devices and the server.",
                    Form.Button("Remove…", () => _ = Ask("Remove the vault from this PC?", AccountTexts.RemoveText, "Remove Vault", model.RemoveVault), "removeVault", "NkDangerButtonStyle"))));
        page.Children.Add(error);
    }

    UIElement AccountCard()
    {
        var rows = new List<UIElement>
        {
            SettingsCards.Row("Email", null, Value(model.Email)),
            SettingsCards.Row("Server", null, Value(model.ServerUrl)),
        };
        if (model.Account is { } account)
        {
            rows.Add(SettingsCards.Row("Stored", null, Value(AccountSettingsModel.Size(account.UsageBytes))));
            if (!account.EmailVerified)
                rows.Add(new TextBlock { Text = "This email address has not been confirmed.", Foreground = Form.Brush("NkAccentWarningBrush"), Style = Form.Style("NkBodyTextStyle") });
        }
        return SettingsCards.Card("Account", null, rows.ToArray());
    }

    UIElement SyncCard()
    {
        var rows = new List<UIElement>
        {
            SettingsCards.Row("Status", SyncStatusText.Live(app),
                Form.Button("Sync Now", () => _ = app.SyncNow(), "syncNow")),
        };
        var status = Form.Text(SyncStatusText.Line(app));
        if (app.Sync.LastError is not null) status.Foreground = Form.Brush("NkAccentWarningBrush");
        rows.Insert(0, status);
        foreach (var line in app.Sync.Problems) rows.Add(Form.Note(line));
        if (SyncStatusText.Integrity(app.Sync.IntegrityWarning) is { } warning)
        {
            var text = Form.Text(warning);
            text.Foreground = Form.Brush("NkAccentWarningBrush");
            rows.Add(text);
            rows.Add(Form.Button("Dismiss", app.Sync.DismissIntegrityWarning, "dismissIntegrity"));
        }
        if (app.Sync.SessionEnded)
            rows.Add(SettingsCards.Row("The server ended this session", "Sign in again to keep syncing.",
                Form.Primary("Sign In…", () => Present(new SignInFlow(app)), "syncSignIn")));
        return SettingsCards.Card("Sync", null, rows.ToArray());
    }

    UIElement DevicesCard() => SettingsCards.Card("Devices", null, model.Devices.Select(device =>
        (UIElement)SettingsCards.Row(device.Name, device.Current ? "This PC" : AccountSettingsModel.PlatformName(device.Platform),
            device.Current ? null : Form.Button("Sign Out…", () => _ = Ask("Sign out this device?",
                $"{device.Name} will have to sign in again.", "Sign Out Device", () => model.SignOutDevice(device)), "signOutDevice"))).ToArray());

    static TextBlock Value(string text) => new()
    {
        Text = text, Style = Form.Style("NkBodyTextStyle"), Foreground = Form.Brush("NkTextSecondaryBrush"), IsTextSelectionEnabled = true,
    };

    /// Credential flows run over the main window, which holds their pending state.
    void Present(CredentialFlow flow)
    {
        LiveMode.Bring(App.MainWindow);
        app.Present(flow);
    }

    async Task Ask(string title, string message, string confirm, Func<Task<bool>> action)
    {
        if (await Dialogs.Confirm(XamlRoot, title, message, confirm)) await action();
    }
}

/// Deleting the account takes its password.
public sealed class DeleteAccountSheet : UserControl, ISheetContent
{
    public DeleteAccountSheet(AccountSettingsModel model)
    {
        var password = "";
        var error = Form.Error();
        Button? delete = null;
        var box = Form.Secret("Password", "", v => { password = v; delete!.IsEnabled = v.Length > 0; }, "deletePassword");
        delete = Form.Button("Delete Account", async () =>
        {
            delete!.IsEnabled = false;
            if (await model.DeleteAccount(password)) Sheets.For(this)?.Close(this);
            else Form.SetError(error, model.Error);
            delete.IsEnabled = password.Length > 0;
        }, "sheetConfirm", "NkDangerButtonStyle");
        delete.IsEnabled = false;
        var buttons = Form.Row(8, Form.Button("Cancel", () => Sheets.For(this)?.Close(this), "sheetCancel"), delete);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        Content = Form.Stack(14, Form.Title("Delete your account"), box, Form.Note(AccountTexts.DeleteText), error, buttons);
    }
}
