using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NetKitty.Logic.App;
using NetKitty.Logic.Settings;

namespace NetKitty.App.Shell;

/// Sync state for the foot of the Vaults sidebar, as SyncFooter on the Mac, with the
/// integrity warning that must be impossible to miss. The vault area places it.
public sealed class SyncFooter : UserControl
{
    readonly AppModel app;
    readonly StackPanel panel = new() { Spacing = 4 };

    public SyncFooter(AppModel app)
    {
        this.app = app;
        Content = panel;
        AutomationProperties.SetAutomationId(this, "syncFooter");
        app.PropertyChanged += OnChanged;
        app.Sync.PropertyChanged += OnChanged;
        Unloaded += (_, _) => { app.PropertyChanged -= OnChanged; app.Sync.PropertyChanged -= OnChanged; };
        Build();
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => DispatcherQueue.TryEnqueue(Build);

    (string Text, string Glyph) Line()
    {
        if (!app.IsSignedIn) return ("Local vault", "");
        if (app.Sync.IsSyncing) return ("Syncing…", "");
        if (app.Sync.IsPostponed) return ("Server busy, trying again shortly", "");
        if (app.Sync.LastError is not null) return ("Sync failed", "");
        return app.Sync.LiveState switch
        {
            Core.Ffi.LiveState.Connected => ("Up to date", ""),
            Core.Ffi.LiveState.Polling => ("Syncing periodically", ""),
            _ => ("Not syncing", ""),
        };
    }

    void Build()
    {
        panel.Children.Clear();
        if (SyncStatusText.Integrity(app.Sync.IntegrityWarning) is { } warning)
        {
            var text = Form.Note("Your sync server may be tampering with data. " + warning);
            text.Foreground = Form.Brush("NkAccentDangerBrush");
            AutomationProperties.SetAutomationId(text, "integrityWarning");
            panel.Children.Add(text);
            panel.Children.Add(Form.Button("Dismiss", app.Sync.DismissIntegrityWarning, "dismissIntegrity", "NkChipButtonStyle"));
        }
        var (line, glyph) = Line();
        var row = new Grid { ColumnSpacing = 6 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new FontIcon { Glyph = glyph, FontSize = 12, Foreground = Form.Brush("NkTextSecondaryBrush") };
        var label = Form.Note(line);
        label.TextWrapping = TextWrapping.NoWrap;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        AutomationProperties.SetAutomationId(label, "syncState");
        Grid.SetColumn(label, 1);
        row.Children.Add(icon);
        row.Children.Add(label);
        if (app.IsSignedIn)
        {
            var sync = new Button { Style = Form.Style("NkIconButtonStyle"), Content = new FontIcon { Glyph = "", FontSize = 12 }, IsEnabled = !app.Sync.IsSyncing };
            sync.Click += (_, _) => _ = app.SyncNow();
            ToolTipService.SetToolTip(sync, "Sync Now");
            AutomationProperties.SetName(sync, "Sync Now");
            AutomationProperties.SetAutomationId(sync, "footerSyncNow");
            Grid.SetColumn(sync, 2);
            row.Children.Add(sync);
        }
        panel.Children.Add(row);
        if (app.IsSignedIn && app.Status?.PendingItems is > 0 and var pending) panel.Children.Add(Form.Note($"{pending} waiting"));
        if (app.Sync.LastError is { } error) panel.Children.Add(Form.Note(error));
        if (app.Sync.SessionEnded)
        {
            var leave = Form.Button("Keep Vault…", async () =>
            {
                if (await Dialogs.Confirm(XamlRoot, "Keep the vault and leave this account?", AccountTexts.LeaveExplanation, "Keep Vault and Leave Account"))
                {
                    try { await app.DetachFromServer(); }
                    catch (Exception e) { await Dialogs.Inform(XamlRoot, "Couldn’t leave the account", e.DisplayMessage()); }
                }
            }, "keepVault");
            ToolTipService.SetToolTip(leave, "For an account that no longer exists, or that you can’t sign in to.");
            panel.Children.Add(Form.Row(8, Form.Button("Sign In…", () => app.Present(new SignInFlow(app)), "footerSignIn"), leave));
        }
        foreach (var problem in app.Sync.Problems) panel.Children.Add(Form.Note(problem));
        if (app.Status?.ItemsNeedingUpdate is > 0 and var count) panel.Children.Add(Form.Note($"{count} items need a newer NetKitty."));
    }
}
