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
    /// What the sidebar shows at its foot. The shell may put its sync status here; until it does,
    /// the foot says whether the vault is local or whose account it syncs with.
    public static Func<AppModel, UIElement>? FooterFactory { get; set; }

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

    public VaultsView(AppModel model)
    {
        app = model;
        context = new VaultContext(model, this, () => XamlRoot);
        model.Vault.Preferences = model.VaultPreferences;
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
        if (app.Vault.HasTeamVaults) column.Children.Add(ScopePicker());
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
        var foot = FooterFactory?.Invoke(app) ?? DefaultFooter();
        Grid.SetRow((FrameworkElement)foot, 1);
        root.Children.Add(foot);
        sidebarHost.Child = root.Id("vaultSidebar");
    }

    UIElement DefaultFooter()
    {
        var status = app.Status;
        var text = status?.SignedIn == true ? status.Email ?? "Signed in" : "Local vault";
        var row = Nk.Row(6, Nk.Icon(status?.SignedIn == true ? Nk.GlyphCloud : Nk.GlyphDrive, 12), Nk.Text(text, Nk.FontCaption, "NkTextSecondaryBrush"));
        return new StackPanel
        {
            Margin = Nk.T(Nk.SpaceMd, 0, Nk.SpaceMd, Nk.SpaceMd),
            Spacing = 6,
            Children = { Nk.Divider(), row },
        }.Id("sidebarFooter");
    }

    /// Personal and team vaults: which one is in view.
    FrameworkElement ScopePicker()
    {
        var vaults = app.Vault.Vaults.Select(v => (v.Id, VaultModel.Title(v) + (v.Writable ? "" : " (view only)")));
        var picker = Fields.Picker(Nk.GlyphPeople, "Vault", app.Vault.SelectedVaultId, vaults,
            id => { if (id is not null) context.Run(() => app.Vault.SelectVault(id)); }, noneTitle: null, title: "", id: "vaultScope");
        ((FrameworkElement)picker).Margin = Nk.T(0, 0, 0, Nk.SpaceSm);
        return picker;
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
            CornerRadius = new CornerRadius(Nk.RadiusMd),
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
