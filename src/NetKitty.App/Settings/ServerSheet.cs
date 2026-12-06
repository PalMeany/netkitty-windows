using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NetKitty.App.Shell;
using NetKitty.Logic.App;

namespace NetKitty.App.Settings;

/// The server URL and the plain-HTTP switch, with Check and Use. In Settings and in the
/// Change… sheet on the welcome screen.
public sealed class ServerFields : UserControl
{
    public ServerForm Form { get; }
    readonly TextBlock status;
    readonly TextBlock error = Shell.Form.Error();
    readonly Button use;
    bool saved;

    public ServerFields(AppModel app, bool inSettings, Action? onApplied = null)
    {
        Form = new ServerForm(app);
        var url = Shell.Form.Field(Form.DefaultUrl, Form.Url, v => Form.Url = v, "serverUrl");
        var insecure = SettingsCards.Switch(Form.AllowInsecure, v => Form.AllowInsecure = v, "Allow plain HTTP on a trusted network", "allowInsecure");
        status = Shell.Form.Note("");
        use = Shell.Form.Primary(inSettings ? "Check and Use" : "Use This Server", async () =>
        {
            saved = await Form.Apply();
            if (saved) onApplied?.Invoke();
        }, "useServer");
        var reset = Shell.Form.Button("Reset to Default", () =>
        {
            url.Text = Form.DefaultUrl;
            insecure.IsOn = false;
        }, "resetServer");
        var actions = Shell.Form.Row(8, use);
        if (inSettings) actions.Children.Add(reset);
        actions.Children.Add(status);
        Content = Shell.Form.Stack(12,
            url,
            SettingsCards.Row("Allow plain HTTP", "Only on a network you trust.", insecure),
            Shell.Form.Note("NetKitty works with any compatible server, including your own. The server only ever stores encrypted data."),
            actions,
            error);
        Form.PropertyChanged += OnChanged;
        Unloaded += (_, _) => Form.PropertyChanged -= OnChanged;
        Update();
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => DispatcherQueue.TryEnqueue(Update);

    void Update()
    {
        use.IsEnabled = Form.TrimmedUrl.Length > 0 && !Form.IsChecking;
        status.Text = Form.IsChecking ? "Checking…" : saved && Form.Info is { } info ? $"Using {info.Name}" : "";
        status.VerticalAlignment = VerticalAlignment.Center;
        Shell.Form.SetError(error, Form.Error);
    }
}

/// "Change…" on the welcome screen.
public sealed class ServerSheet : UserControl, ISheetContent
{
    public ServerSheet(AppModel app)
    {
        var fields = new ServerFields(app, inSettings: false, onApplied: () => Sheets.For(this)?.Close(this));
        var cancel = Form.Button("Cancel", () => Sheets.For(this)?.Close(this), "sheetCancel");
        cancel.HorizontalAlignment = HorizontalAlignment.Left;
        Content = Form.Stack(14, Form.Title("Sync server"), fields, cancel);
    }
}
