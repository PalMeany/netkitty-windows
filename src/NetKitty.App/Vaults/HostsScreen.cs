using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Vault;

namespace NetKitty.App.Vaults;

/// The Hosts section, as Termius lays it out: the omnibox, the section toolbar, then groups and
/// hosts as cards. Single click selects, double click connects (or opens a group).
sealed class HostsScreen : ScreenBase
{
    readonly TextBox omnibox;
    readonly Button connectButton;
    readonly HyperlinkButton saveAsHost;
    readonly Button clearSearch;
    readonly HashSet<string> tagFilter = [];
    string? groupId;
    string? selection;

    public HostsScreen(VaultContext context) : base(context)
    {
        omnibox = Nk.BareTextBox("", "Find a host or ssh user@hostname…").Id("omnibox").Named("Find a host or connect");
        omnibox.OnEnter(ConnectFromOmnibox);
        omnibox.TextChanged += (_, _) => Refresh();
        clearSearch = Nk.IconButton(Nk.GlyphClose, "Clear", () => omnibox.Text = "", "omniboxClear", "NkTextTertiaryBrush");
        clearSearch.Width = clearSearch.Height = 24;
        saveAsHost = Nk.Link("Save as Host", () => { if (QuickTarget is { } t) SaveAsHost(t); }, "omniboxSaveHost", "NkTextSecondaryBrush");
        saveAsHost.FontSize = Nk.FontCaption;
        connectButton = Nk.Primary("Connect", ConnectFromOmnibox, "omniboxConnect");
        connectButton.MinHeight = Nk.OmniboxHeight - 8;
        connectButton.Padding = Nk.T(Nk.SpaceMd, 0);
        var omniRow = Nk.Columns("*,auto,auto,auto", omnibox, clearSearch, saveAsHost, connectButton);
        var omni = new Border
        {
            Background = Nk.B("NkBgSelectedBrush"),
            CornerRadius = new CornerRadius(Nk.RadiusMd),
            Padding = Nk.T(Nk.SpaceMd, 0, 4, 0),
            Height = Nk.OmniboxHeight,
            Child = omniRow,
        };

        var menu = Nk.Menu(
            Nk.Item("New Host", NewHost, Nk.GlyphServer),
            Nk.Item("New Group", () => OpenGroup(Drafts.Group(groupId)), Nk.GlyphGroup),
            Nk.Separator(),
            Nk.Item("Import from SSH Config…", ImportSshConfig, Nk.GlyphImport),
            Nk.Item("Import Hosts…", ImportHosts, Nk.GlyphImport),
            Nk.Item("Cloud Import…", CloudImport, Nk.GlyphCloud));
        var split = Nk.Split("New host", NewHost, menu, "addHost");
        var left = Nk.Row(Nk.SpaceSm, split);
        if (VaultHooks.OpenLocalTerminal is { } local)
            left.Children.Add(Nk.Toolbar(Nk.GlyphTerminal, "Terminal", local, "localTerminal").Tip("Local Terminal"));
        left.Children.Add(Nk.Toolbar(Nk.GlyphUsb, "Serial", () => SerialDialog.Show(C, groupId, null), "serial").Tip("Connect to a serial port"));
        toolbarTrailing = new Border();
        var toolbar = Nk.Columns("auto,*,auto", left, new Border(), toolbarTrailing);
        toolbar.Height = 36;
        var band = Nk.Column(Nk.SpaceSm, omni, toolbar);
        band.Padding = Nk.T(Nk.SpaceXl, Nk.SpaceMd, Nk.SpaceXl, Nk.SpaceSm);
        SetBand(band);
    }

    readonly Border toolbarTrailing;

    string Search => omnibox.Text;
    bool ViewOnly => C.Vault.IsViewReadOnly;
    VaultLayout CardLayout => Layout(VaultViewSection.Hosts);

    HostListing Listing => C.Vault.Listing(groupId, Search, tagFilter, Sort(VaultViewSection.Hosts));

    /// What Enter connects to without a saved host. A bare name counts only when no saved host
    /// matches it, so typing to search never turns into a connection.
    QuickConnectTarget? QuickTarget
    {
        get
        {
            var listing = Listing;
            return QuickConnectTarget.Parse(Search, allowsBareName: listing.Hosts.Count == 0 && listing.Groups.Count == 0);
        }
    }

    bool NewHostOpen => C.Inspector.OpenKey == "host:new";

    protected override IEnumerable<UIElement?> Build()
    {
        UpdateOmnibox();
        toolbarTrailing.Child = new ViewControls(VaultViewSection.Hosts, C.Preferences, "hosts", Refresh,
            () => C.Vault.AllTags, tagFilter);
        if (groupId is not null && C.Vault.Group(groupId) is null) groupId = null;

        var listing = Listing;
        var items = new List<UIElement?>();
        if (groupId is not null) items.Add(Breadcrumbs());
        var first = true;
        if (listing.Groups.Count > 0)
        {
            items.AddRange(Block("Groups", GroupCards(listing.Groups), first));
            first = false;
        }
        if (listing.Hosts.Count > 0 || NewHostOpen)
        {
            items.AddRange(Block("Hosts", HostCards(listing.Hosts), first));
            first = false;
        }
        if (listing.Serials.Count > 0)
            items.AddRange(Block("Serial", SerialCards(listing.Serials), first));
        if (listing.IsEmpty && !NewHostOpen) items.Add(EmptyState());
        return items;
    }

    void UpdateOmnibox()
    {
        var typed = Search.Trim().Length > 0;
        var target = QuickTarget;
        var ready = target is not null || (typed && Listing.Hosts.Count == 1);
        connectButton.IsEnabled = ready;
        clearSearch.Visibility = Search.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        saveAsHost.Visibility = target is not null ? Visibility.Visible : Visibility.Collapsed;
        if (target is not null) saveAsHost.Tip($"Make a host from {target.Label} instead of connecting");
    }

    // MARK: Omnibox

    /// One matching host connects. An address connects at once, unsaved, as Termius does.
    void ConnectFromOmnibox()
    {
        var typed = Search.Trim().Length > 0;
        var listing = Listing;
        var target = QuickTarget;
        if (target is null && typed && listing.Hosts.Count == 1)
        {
            C.Connect(listing.Hosts[0]);
            return;
        }
        if (target is null) return;
        omnibox.Text = "";
        if (VaultHooks.QuickConnect is { } quick)
        {
            if (quick(target) is { } problem) _ = Dialogs.Inform(C.Root, "Can’t connect", problem);
            return;
        }
        // No unsaved connections here yet: a new host with the address, which connects once saved.
        SaveAsHost(target, connectWhenSaved: true);
    }

    /// A new host with the address filled in, for the inspector to save.
    void SaveAsHost(QuickConnectTarget target, bool connectWhenSaved = false)
    {
        var draft = Drafts.Host(groupId) with { Label = target.Host, Address = target.Host, Port = target.Port };
        if (target.Kind == QuickConnectTarget.TargetKind.Telnet)
            draft = draft with { Protocol = "telnet", TelnetPort = target.Port, Port = 22 };
        if (target.Kind == QuickConnectTarget.TargetKind.Mosh) draft = draft with { Protocol = "mosh" };
        if (target.Username is { } user && C.Vault.Identities.FirstOrDefault(i => i.Username == user) is { } identity)
            draft = draft with { IdentityId = identity.Id };
        omnibox.Text = "";
        OpenHost(draft, draft.IdentityId is null ? target.Username : null, connectWhenSaved);
    }

    // MARK: Breadcrumbs

    UIElement Breadcrumbs()
    {
        var row = Nk.Row(6);
        row.Margin = Nk.T(0, Nk.SpaceSm, 0, 0);
        row.Children.Add(Nk.Link("All hosts", () => Open(null), "breadcrumbAll"));
        foreach (var group in C.Vault.GroupPath(groupId))
        {
            row.Children.Add(Nk.Icon(Nk.GlyphChevronRight, 10, "NkTextTertiaryBrush"));
            if (group.Id == groupId)
                row.Children.Add(Nk.Text(group.Name, Nk.FontBody, "NkTextSecondaryBrush"));
            else
                row.Children.Add(Nk.Link(group.Name, () => Open(group.Id), "breadcrumb." + group.Name));
        }
        return row.Id("breadcrumbs");
    }

    void Open(string? group)
    {
        groupId = group;
        selection = null;
        Refresh();
    }

    // MARK: Cards

    bool IsMarked(string? id) => id is not null && (selection == id || C.Inspector.OpenKey?.EndsWith(":" + id) == true);

    AdaptiveGrid GroupCards(IReadOnlyList<GroupRecord> groups)
    {
        var grid = CardGrid.Make(CardLayout);
        foreach (var group in groups)
        {
            var card = new VaultCard(CardLayout, Nk.SymbolBadge(Nk.GlyphGroup), group.Name, C.Vault.GroupSubtitle(group.ItemId()),
                "groupCard", isSelected: IsMarked(group.Id), showsEdit: !ViewOnly, locked: group.ReadOnly,
                onEdit: () => OpenGroup(group));
            card.Selected += () => Select(group.Id);
            card.Opened += () => Open(group.Id);
            card.ContextFlyout = Nk.Menu(
                Nk.Item("Open", () => Open(group.Id), Nk.GlyphChevronRight),
                Nk.Item("Edit Group", () => OpenGroup(group), Nk.GlyphEdit, !group.ReadOnly && !ViewOnly),
                Nk.Item("New Subgroup", () => OpenGroup(Drafts.Group(group.Id)), Nk.GlyphGroup, !ViewOnly),
                Nk.Item("New Host in Group", () => OpenHost(Drafts.Host(group.Id)), Nk.GlyphAdd, !ViewOnly),
                Nk.Separator(),
                Nk.Item("Delete Group…", () => DeleteGroup(group), Nk.GlyphDelete, !ViewOnly, danger: true));
            grid.Children.Add(card);
        }
        return grid;
    }

    AdaptiveGrid HostCards(IReadOnlyList<HostRecord> hosts)
    {
        var grid = CardGrid.Make(CardLayout);
        if (NewHostOpen)
            grid.Children.Add(new VaultCard(CardLayout, Nk.SymbolBadge(Nk.GlyphServer), "Enter IP or Hostname…", "ssh", "newHostCard",
                isSelected: true, showsEdit: false, placeholder: true));
        foreach (var host in hosts)
        {
            var card = new VaultCard(CardLayout, Nk.HostBadge(host), host.Label, C.Vault.Subtitle(host), "hostCard",
                detail: string.Join(", ", host.Tags), isSelected: IsMarked(host.Id), showsEdit: !ViewOnly,
                locked: host.ReadOnly, onEdit: () => OpenHost(host));
            card.Selected += () => Select(host.Id);
            card.Opened += () => C.Connect(host);
            card.ContextFlyout = HostMenu(host);
            card.Tip(HostRecordExtensions.AddressText(host.Address, host.Port));
            grid.Children.Add(card);
        }
        return grid;
    }

    MenuFlyout HostMenu(HostRecord host)
    {
        var move = new MenuFlyoutSubItem { Text = "Move to", IsEnabled = !host.ReadOnly && !ViewOnly };
        move.Items.Add(Nk.Item("No Group", () => C.Run(() => C.Vault.Save(host with { GroupId = null }))));
        foreach (var group in C.Vault.Groups)
            move.Items.Add(Nk.Item(group.Name, () => C.Run(() => C.Vault.Save(host with { GroupId = group.Id }))));
        return Nk.Menu(
            Nk.Item("Connect", () => C.Connect(host), Nk.GlyphConnect),
            VaultHooks.OpenSftp is { } sftp ? Nk.Item("Open in SFTP", () => sftp(host), Nk.GlyphFolder, host.Proto().HasSsh) : null,
            Nk.Separator(),
            Nk.Item("Edit Host Details", () => OpenHost(host), Nk.GlyphEdit, !host.ReadOnly && !ViewOnly),
            Nk.Item("Duplicate", () => Duplicate(host), Nk.GlyphCopy, !ViewOnly),
            move,
            VaultHooks.ShareHost is { } share ? Nk.Item("Share…", () => share(host), Nk.GlyphShare) : null,
            Nk.Item("Copy Address", () => Nk.CopyText(HostRecordExtensions.AddressText(host.Address, host.Port)), Nk.GlyphCopy),
            Nk.Separator(),
            Nk.Item("Remove", () => DeleteHost(host), Nk.GlyphDelete, !ViewOnly, danger: true));
    }

    AdaptiveGrid SerialCards(IReadOnlyList<SerialHostRecord> serials)
    {
        var grid = CardGrid.Make(CardLayout);
        foreach (var serial in serials)
        {
            var card = new VaultCard(CardLayout, Nk.SymbolBadge(Nk.GlyphUsb), serial.Label, serial.Subtitle(), "serialCard",
                detail: serial.Path, isSelected: IsMarked(serial.Id), locked: serial.ReadOnly,
                onEdit: () => SerialDialog.Show(C, groupId, serial));
            card.Selected += () => Select(serial.Id);
            card.Opened += () => OpenSerial(serial);
            card.ContextFlyout = Nk.Menu(
                Nk.Item("Connect", () => OpenSerial(serial), Nk.GlyphConnect, VaultHooks.OpenSerial is not null),
                Nk.Item("Edit", () => SerialDialog.Show(C, groupId, serial), Nk.GlyphEdit, !serial.ReadOnly),
                Nk.Separator(),
                Nk.Item("Remove", () => DeleteSerial(serial), Nk.GlyphDelete, danger: true));
            card.Tip(serial.Path);
            grid.Children.Add(card);
        }
        return grid;
    }

    static void OpenSerial(SerialHostRecord serial) => VaultHooks.OpenSerial?.Invoke(serial);

    UIElement EmptyState()
    {
        if (Search.Length > 0 || tagFilter.Count > 0)
        {
            var target = QuickTarget;
            return Nk.EmptyState(Nk.GlyphSearch, "No matching hosts",
                target is not null ? $"Press Enter to connect to {target.Label}." : "Try another name, address or tag.");
        }
        if (ViewOnly)
            return Nk.EmptyState(Nk.GlyphServer, "No hosts here yet", "This team vault has no hosts, and you can only read it.");
        return Nk.EmptyState(Nk.GlyphServer, groupId is null ? "Create your first host" : "This group is empty",
            "Add a host to connect to it, browse its files or forward ports.",
            Nk.Primary("New Host", NewHost, "emptyNewHost"));
    }

    void Select(string? id)
    {
        selection = id;
        Refresh();
        View.Focus(FocusState.Programmatic);
    }

    protected override void BackgroundTapped()
    {
        if (selection is null) return;
        selection = null;
        Refresh();
    }

    /// Enter connects, E opens the details and Delete removes, on the selected card.
    protected override void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (selection is not { } id) return;
        var key = e.Key;
        if (C.Vault.Host(id) is { } host)
        {
            if (key == Windows.System.VirtualKey.Enter) C.Connect(host);
            else if (key == Windows.System.VirtualKey.E && !ViewOnly) OpenHost(host);
            else if (key == Windows.System.VirtualKey.Delete && !ViewOnly) DeleteHost(host);
            else return;
        }
        else if (C.Vault.Group(id) is { } group)
        {
            if (key == Windows.System.VirtualKey.Enter) Open(id);
            else if (key == Windows.System.VirtualKey.E && !ViewOnly) OpenGroup(group);
            else if (key == Windows.System.VirtualKey.Delete && !ViewOnly) DeleteGroup(group);
            else return;
        }
        else if (C.Vault.SerialHost(id) is { } serial)
        {
            if (key == Windows.System.VirtualKey.Enter) OpenSerial(serial);
            else if (key == Windows.System.VirtualKey.E) SerialDialog.Show(C, groupId, serial);
            else if (key == Windows.System.VirtualKey.Delete) DeleteSerial(serial);
            else return;
        }
        else return;
        e.Handled = true;
    }

    // MARK: Inspector

    public void NewHost() => OpenHost(Drafts.Host(groupId));

    public void Edit(string hostId)
    {
        if (C.Vault.Host(hostId) is { } host) OpenHost(host);
    }

    void OpenHost(HostRecord host, string? username = null, bool connectWhenSaved = false)
    {
        if (ViewOnly && host.Id is null) return;
        var editor = new HostEditor(C.Vault, host, username, connectWhenSaved);
        var inspector = new HostInspector(C, editor, () => C.Inspector.Close(), OpenHost);
        C.Inspector.Open("host:" + (host.Id ?? "new"), inspector.Panel, editor);
    }

    void OpenGroup(GroupRecord group)
    {
        var editor = new GroupEditor(C.Vault, group);
        C.Inspector.Open("group:" + (group.Id ?? "new"), GroupInspector.Make(C, editor), editor);
    }

    // MARK: Edits

    void Duplicate(HostRecord host) => C.Run(() =>
    {
        var id = C.Vault.Save(host with { Id = null, Label = $"{host.Label} copy" });
        if (C.Vault.Host(id) is { } copy) OpenHost(copy);
    });

    async void DeleteHost(HostRecord host)
    {
        if (!await Dialogs.Confirm(C.Root, "Delete this host?", "This removes it from every device that syncs with this vault.", "Delete")) return;
        if (C.Inspector.OpenKey == "host:" + host.Id) C.Inspector.Close();
        C.Run(() => C.Vault.Delete(host.ItemId()));
        selection = null;
    }

    async void DeleteGroup(GroupRecord group)
    {
        if (!await Dialogs.Confirm(C.Root, "Delete this group?", "Its hosts stay in the vault.", "Delete")) return;
        if (C.Inspector.OpenKey == "group:" + group.Id) C.Inspector.Close();
        C.Run(() =>
        {
            C.Vault.Delete(group.ItemId());
            if (groupId == group.Id) groupId = group.ParentId;
        });
    }

    async void DeleteSerial(SerialHostRecord serial)
    {
        if (!await Dialogs.Confirm(C.Root, "Delete this serial connection?", "This removes it from every device that syncs with this vault.", "Delete")) return;
        C.Run(() => C.Vault.Delete(serial.ItemId()));
    }

    // MARK: Imports

    async void ImportSshConfig()
    {
        try { await SshConfigImportDialog.Run(C); }
        catch (Exception error) { await Dialogs.Inform(C.Root, "Import failed", ErrorText.Display(error)); }
    }

    void ImportHosts() => HostImportDialog.Show(C, groupId);
    void CloudImport() => CloudImportDialog.Show(C);
}
