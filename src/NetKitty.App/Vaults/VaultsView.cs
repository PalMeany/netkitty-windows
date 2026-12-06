using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NetKitty.Core.Ffi;
using NetKitty.Logic.App;
using NetKitty.Logic.Vault;

namespace NetKitty.App.Vaults;

public enum VaultSection { Hosts, Keychain, Forwards, Snippets, KnownHosts, Logs, Conflicts }

/// What every section needs: the app, the vault, the view choices and the inspector.
sealed class VaultContext(AppModel app, IInspectorHost inspector, Func<XamlRoot?> root)
{
    public AppModel App { get; } = app;
    public VaultModel Vault => App.Vault;
    public VaultPreferences Preferences => App.VaultPreferences;
    public IInspectorHost Inspector { get; } = inspector;
    public XamlRoot? Root => root();

    /// Connect on a host: a terminal tab, through the pool.
    public void Connect(HostRecord host) => App.ConnectHost(host);

    /// Runs a vault edit, and says what went wrong in a dialog if it fails.
    public async void Run(Action action)
    {
        try { action(); }
        catch (Exception error) { await Dialogs.Inform(Root, "That didn’t work", ErrorText.Display(error)); }
    }
}

/// A section of the Vaults tab.
interface IVaultScreen
{
    FrameworkElement View { get; }
    /// Draws what changed in the vault.
    void Refresh();
    /// Ctrl+F: the section's search field.
    void FocusSearch();
}

/// The Vaults tab: the section sidebar, the section, and the inspector on the right, as
/// `MainView` on the Mac. Owner: vault. Built in code (see `Nk`), so the whole tab is drawn again
/// when the theme changes.
public sealed partial class VaultsView : UserControl, IInspectorHost
{

    readonly AppModel app;
    readonly VaultContext context;
    readonly Grid layout = new();
    readonly Border sidebarHost = new();
    readonly Border contentHost = new();
    readonly Border inspectorHost = new();
    readonly Border inspectorLine = new();
    readonly Dictionary<VaultSection, IVaultScreen> screens = [];
    VaultSection section = VaultSection.Hosts;
    ItemEditor? openEditor;
    string? openKey;
    bool refreshQueued;
    NetKitty.App.Shell.SyncFooter? footer;

    public VaultsView(AppModel model)
    {
        app = model;
        context = new VaultContext(model, this, () => XamlRoot);
        model.Vault.Preferences = model.VaultPreferences;
        VaultHooks.ShareHost ??= host => NetKitty.App.Teams.ShareHostSheet.Present(model, host);
        SecurityKeyPromptPresenter.Attach(model, () => XamlRoot);
        this.Id("vaultsView");

        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(sidebarHost, 0);
        Grid.SetColumn(contentHost, 2);
        Grid.SetColumn(inspectorLine, 3);
        Grid.SetColumn(inspectorHost, 4);
        inspectorLine.Width = 1;
        layout.Children.Add(sidebarHost);
        var line = new Border { Width = 1 };
        Grid.SetColumn(line, 1);
        layout.Children.Add(line);
        layout.Children.Add(contentHost);
        layout.Children.Add(inspectorLine);
        layout.Children.Add(inspectorHost);
        Content = layout;

        Loaded += (_, _) => Retheme();
        ActualThemeChanged += (_, _) => Retheme();
        model.Vault.Changed += (_, _) => QueueRefresh();
        model.History.Changed += (_, _) => { if (section == VaultSection.Logs) QueueRefresh(); };
        model.Forwards.StatusChanged += _ => { if (section == VaultSection.Forwards) QueueRefresh(); };
        model.VaultSectionRequested += name =>
        {
            var target = name switch
            {
                "keychain" => VaultSection.Keychain,
                "forwards" => VaultSection.Forwards,
                "snippets" => VaultSection.Snippets,
                "knownHosts" => VaultSection.KnownHosts,
                "logs" => VaultSection.Logs,
                "conflicts" => VaultSection.Conflicts,
                _ => VaultSection.Hosts,
            };
            DispatcherQueue.TryEnqueue(() => Show(target));
        };
        model.EditHostRequested += id => DispatcherQueue.TryEnqueue(() => EditHost(id));
        Retheme();
    }

    /// Draws everything again in the theme in effect.
    void Retheme()
    {
        Nk.Theme = ActualTheme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
        layout.Background = Nk.B("NkBgAppBrush");
        ((Border)layout.Children[1]).Background = Nk.B("NkBorderSubtleBrush");
        inspectorLine.Background = Nk.B("NkBorderSubtleBrush");
        screens.Clear();
        DrawSidebar();
        ShowScreen();
        if (inspectorHost.Child is not null && openKey is not null)
        {
            // An open inspector is drawn from its editor again by the section that opened it.
            Close();
        }
    }

    /// Vault edits come in on the UI thread, sync on others: draw once, on the UI thread.
    void QueueRefresh()
    {
        if (refreshQueued) return;
        refreshQueued = true;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            refreshQueued = false;
            DrawSidebar();
            Current?.Refresh();
        });
    }

    IVaultScreen? Current => screens.GetValueOrDefault(section);

    // MARK: Sidebar

    void DrawSidebar()
    {
        var column = Nk.Column(2);
        column.Padding = Nk.T(Nk.SpaceSm, Nk.SpaceMd, Nk.SpaceSm, Nk.SpaceSm);
        column.Children.Add(Item(VaultSection.Hosts, "Hosts", Nk.GlyphServer, "sidebarHosts"));
        column.Children.Add(Item(VaultSection.Keychain, "Keychain", Nk.GlyphKey, "sidebarKeychain"));
        column.Children.Add(Item(VaultSection.Forwards, "Port Forwarding", Nk.GlyphForwards, "sidebarForwards"));
        column.Children.Add(Item(VaultSection.Snippets, "Snippets", Nk.GlyphSnippet, "sidebarSnippets"));
        column.Children.Add(Item(VaultSection.KnownHosts, "Known Hosts", Nk.GlyphShield, "sidebarKnownHosts"));
        column.Children.Add(Item(VaultSection.Logs, "Logs", Nk.GlyphHistory, "sidebarLogs"));
        if (app.Vault.Conflicts.Count > 0)
            column.Children.Add(Item(VaultSection.Conflicts, "Conflicts", Nk.GlyphConflict, "sidebarConflicts", app.Vault.Conflicts.Count));
        else if (section == VaultSection.Conflicts)
            Show(VaultSection.Hosts);

        var root = new Grid { Width = Nk.SidebarWidth, Background = Nk.B("NkBgSidebarBrush") };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(column);
        // The shell's sync footer: state, Sync now, a session that ended.
        // As on the Mac: a hairline above it, inset like the sidebar's items.
        var foot = footer ??= new NetKitty.App.Shell.SyncFooter(app);
        if (foot.Parent is Border old) old.Child = null;
        var footFrame = new Border
        {
            Child = foot,
            BorderBrush = Nk.B("NkBorderSubtleBrush"),
            BorderThickness = Nk.T(0, 1, 0, 0),
            Margin = Nk.T(Nk.SpaceSm, 0, Nk.SpaceSm, 0),
            Padding = Nk.T(Nk.SpaceSm, Nk.SpaceSm, Nk.SpaceSm, Nk.SpaceMd),
        };
        Grid.SetRow(footFrame, 1);
        root.Children.Add(footFrame);
        sidebarHost.Child = root.Id("vaultSidebar");
    }

    Button Item(VaultSection target, string title, string glyph, string id, int badge = 0)
    {
        var selected = section == target;
        var row = Nk.Columns("20,*,auto", Nk.Icon(glyph, 15, selected ? "NkTextPrimaryBrush" : "NkTextSecondaryBrush"), Nk.Text(title));
        if (badge > 0)
        {
            var count = new Border
            {
                Background = Nk.B("NkAccentWarningBrush"),
                Opacity = 0.6,
                CornerRadius = new CornerRadius(8),
                Padding = Nk.T(6, 1),
                Child = Nk.Text(badge.ToString(), Nk.FontMicro),
            };
            Grid.SetColumn(count, 2);
            row.Children.Add(count);
        }
        var button = new Button
        {
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Height = 34,
            Padding = Nk.T(Nk.SpaceSm, 0),
            CornerRadius = Nk.CornerMd,
            BorderThickness = Nk.T(0),
            Background = selected ? Nk.B("NkBgSelectedBrush") : Nk.Transparent,
        };
        button.Resources["ButtonBackgroundPointerOver"] = selected ? Nk.B("NkBgSelectedBrush") : Nk.B("NkBgHoverBrush");
        button.Resources["ButtonBackgroundPressed"] = Nk.B("NkBgSelectedBrush");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, badge > 0 ? $"{title}, {badge}" : title);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(button, selected ? "Selected" : "");
        button.Click += (_, _) => Show(target);
        return button.Id(id);
    }

    // MARK: Sections

    /// Goes to a section, closing what the inspector shows.
    public void Show(VaultSection target)
    {
        if (target == section && Current is not null) return;
        Close();
        section = target;
        DrawSidebar();
        ShowScreen();
    }

    void ShowScreen()
    {
        if (!screens.TryGetValue(section, out var screen))
        {
            screen = section switch
            {
                VaultSection.Hosts => new HostsScreen(context),
                VaultSection.Keychain => new KeychainScreen(context),
                VaultSection.Forwards => new ForwardsScreen(context),
                VaultSection.Snippets => new SnippetsScreen(context),
                VaultSection.KnownHosts => new KnownHostsScreen(context),
                VaultSection.Logs => new LogsScreen(context, this),
                _ => new ConflictsScreen(context),
            };
            screens[section] = screen;
        }
        screen.Refresh();
        contentHost.Child = screen.View;
    }

    /// Ctrl+F or Ctrl+K from the shell: the section's search.
    public void FocusSearch() => Current?.FocusSearch();

    /// File › New Host (Ctrl+N): a new host in the open group.
    public void NewHost()
    {
        Show(VaultSection.Hosts);
        (Current as HostsScreen)?.NewHost();
    }

    /// Opens a saved host in the inspector, as Edit Host from a tab or the Logs does.
    public void EditHost(string hostId)
    {
        Show(VaultSection.Hosts);
        (Current as HostsScreen)?.Edit(hostId);
    }

    // MARK: Inspector

    public string? OpenKey => openKey;
    public XamlRoot? Root => XamlRoot;

    public void Open(string key, FrameworkElement panel, ItemEditor? editor = null)
    {
        if (openEditor is not null && !ReferenceEquals(openEditor, editor)) openEditor.Flush();
        openEditor = editor;
        openKey = key;
        inspectorHost.Child = panel;
        inspectorHost.Visibility = Visibility.Visible;
        inspectorLine.Visibility = Visibility.Visible;
        Current?.Refresh();
    }

    public void Close()
    {
        openEditor?.Flush();
        openEditor = null;
        openKey = null;
        inspectorHost.Child = null;
        inspectorHost.Visibility = Visibility.Collapsed;
        inspectorLine.Visibility = Visibility.Collapsed;
        Current?.Refresh();
    }
}
