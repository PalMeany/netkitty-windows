using System.ComponentModel;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Vault;

namespace NetKitty.App.Vaults;

/// Host Details in the inspector, as `HostInspector` on the Mac. Every change saves itself once
/// the host has an address and a port; there is no Save button. The fields are drawn again only
/// when what is shown changes (the protocol, Show more, the credentials), never while typing.
sealed class HostInspector
{
    readonly VaultContext c;
    readonly HostEditor editor;
    readonly Action<HostRecord, string?, bool> reopen;
    Border badgeSlot = new();
    Border errorSlot = new();
    readonly Button connect;
    bool showMore;

    public InspectorPanel Panel { get; }

    public HostInspector(VaultContext context, HostEditor editor, Action close, Action<HostRecord, string?, bool> reopen)
    {
        c = context;
        this.editor = editor;
        this.reopen = reopen;
        Panel = new InspectorPanel(editor.Title, close);
        connect = Nk.Primary("Connect", Connect, "inspectorConnect", wide: true);
        connect.KeyboardAccelerators.Add(new Microsoft.UI.Xaml.Input.KeyboardAccelerator
        {
            Key = Windows.System.VirtualKey.Enter,
            Modifiers = Windows.System.VirtualKeyModifiers.Control,
        });
        Panel.SetFooter(connect);
        editor.PropertyChanged += Changed;
        editor.Saved += host => c.Inspector.Open("host:" + host.Id, Panel, editor);
        editor.ConnectRequested += host => c.Connect(host);
        Draw();
    }

    void Changed(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(HostEditor.ItemId):
                Panel.Title = editor.Title;
                Panel.SetMenu(Menu());
                break;
            case nameof(HostEditor.Label) or nameof(HostEditor.Tags):
                badgeSlot.Child = Badge();
                break;
            case nameof(HostEditor.Error):
                errorSlot.Child = Nk.FormError(editor.Error);
                break;
        }
        connect.IsEnabled = editor.CanConnect;
    }

    void Connect()
    {
        if (!editor.Connect()) Draw();
    }

    MenuFlyout? Menu()
    {
        if (editor.IsNew) return null;
        var host = editor.Record;
        return Nk.Menu(
            Nk.Item("Connect", Connect, Nk.GlyphConnect, editor.CanConnect),
            VaultHooks.OpenSftp is { } sftp ? Nk.Item("Open in SFTP", () => sftp(c.Vault.Host(host.Id) ?? host), Nk.GlyphFolder, editor.Protocol.HasSsh) : null,
            Nk.Separator(),
            Nk.Item("Duplicate", () =>
            {
                if (editor.Duplicate() is { } copy) reopen(copy, null, false);
            }, Nk.GlyphCopy, editor.IsValid),
            VaultHooks.ShareHost is { } share ? Nk.Item("Share…", () => share(c.Vault.Host(host.Id) ?? host), Nk.GlyphShare) : null,
            Nk.Item("Copy Address", () => Nk.CopyText(editor.AddressForCopy), Nk.GlyphCopy, editor.Address.Trim().Length > 0),
            Nk.Separator(),
            Nk.Item("Remove Host", Remove, Nk.GlyphDelete, !editor.IsReadOnly, danger: true));
    }

    async void Remove()
    {
        if (!await Dialogs.Confirm(c.Root, "Remove this host?", "This removes it from every device that syncs with this vault.", "Remove")) return;
        if (editor.Remove()) c.Inspector.Close();
        else Draw();
    }

    Border Badge() => editor.IsNew && editor.OS == HostOS.Generic
        ? Nk.SymbolBadge(Nk.GlyphServer, size: Nk.FieldHeight)
        : Nk.OsBadge(editor.OS, Nk.FieldHeight);

    /// Draws the sections again.
    void Draw()
    {
        Panel.SetMenu(Menu());
        connect.IsEnabled = editor.CanConnect;
        badgeSlot = new Border { Child = Badge() };
        errorSlot = new Border();
        var locked = editor.IsReadOnly;
        var sections = new List<UIElement?>();
        if (editor.Record.ReadOnly)
            sections.Add(Nk.Notice("A newer NetKitty wrote this host. Update to edit it.", "NkTextSecondaryBrush", Nk.GlyphLock));

        var address = Fields.Text(null, "IP or Hostname", editor.Address, v => editor.Address = v, "hostAddress", "Address");
        sections.Add(InspectorPanel.Section("Address", Nk.Columns("auto,*", badgeSlot, address)));

        sections.Add(InspectorPanel.Section("General",
            Fields.Text(null, "Label", editor.Label, v => editor.Label = v, "hostLabel"),
            Fields.Picker(Nk.GlyphGroup, "Parent Group", editor.GroupId, c.Vault.Groups.Select(g => (g.ItemId(), g.Name)),
                v => editor.GroupId = v, id: "hostGroup"),
            Fields.Tags(editor.Tags, t => { editor.AddTag(t); Draw(); }, t => { editor.RemoveTag(t); Draw(); }),
            Fields.Picker(Nk.GlyphKey, "Backspace sends", editor.Backspace.Value,
                BackspaceMode.Choices.Concat(BackspaceMode.Choices.Contains(editor.Backspace) ? [] : [editor.Backspace]).Select(b => (b.Value, b.Title)),
                v => { editor.Backspace = BackspaceMode.From(v); Draw(); }, noneTitle: null, id: "hostBackspace")));

        sections.Add(InspectorPanel.Section(null, ProtocolBlock().ToArray()));
        errorSlot.Child = Nk.FormError(editor.Error);
        sections.Add(errorSlot);
        Panel.SetContent(sections.ToArray());
        Panel.SetReadOnly(locked);
    }

    IEnumerable<UIElement?> ProtocolBlock()
    {
        var proto = editor.Protocol;
        var choices = HostProtocol.Choices.Select(p => (p.Stored, p.Title)).ToList();
        if (!proto.IsKnown) choices.Add((proto.Stored, proto.Title));
        var picker = new Segmented<string>(choices, proto.Stored, "hostProtocol");
        picker.Changed += v =>
        {
            editor.Protocol = HostProtocol.From(v);
            Draw();
        };
        yield return Nk.Caption("Protocol");
        yield return picker;
        if (proto == HostProtocol.Telnet)
        {
            yield return Fields.Port("Telnet on", "23", editor.TelnetPortText, v => editor.TelnetPortText = v, "hostTelnetPort",
                v => ushort.TryParse(v, out var p) && p > 0);
            yield return Nk.Caption("Telnet sends everything unencrypted, passwords too. Sign in at the server’s own prompt.").Id("telnetNote");
        }
        else
        {
            yield return Fields.Port("SSH on", "22", editor.PortText, v => editor.PortText = v, "hostPort",
                v => ushort.TryParse(v, out var p) && p > 0);
        }
        if (proto == HostProtocol.Mosh) yield return MoshLine();
        if (proto.UsesCredentials)
        {
            yield return Nk.Divider();
            yield return Credentials();
        }
        if (showMore)
        {
            yield return Nk.Divider();
            foreach (var field in proto == HostProtocol.Telnet ? TelnetMore() : SshMore()) yield return field;
        }
        yield return Nk.Link(showMore ? "Show less" : "Show more", () =>
        {
            showMore = !showMore;
            Draw();
        }, "hostShowMore", "NkTextSecondaryBrush");
    }

    /// Mosh needs mosh-client on this PC; the core finds it on the PATH.
    static UIElement MoshLine()
    {
        string? path = null;
        try { path = NetkittyFfiMethods.FindMoshClient(); } catch (Exception) { }
        return path is not null
            ? Nk.Caption($"Uses mosh-client at {path}.")
            : Nk.Notice("Mosh needs mosh-client on this PC, on the PATH. Install it, then connect again.");
    }

    UIElement Credentials()
    {
        var column = Nk.Column(Nk.SpaceSm, Heading("Credentials"));
        if (editor.OwnIdentity is { } identity && !editor.ReplacingCredentials)
        {
            var text = Nk.Column(1, Nk.Text(identity.Username),
                Nk.Text($"Identity “{identity.Label}” · {editor.IdentityKind(identity)}", Nk.FontCaption, "NkTextSecondaryBrush", wrap: true));
            column.Children.Add(Nk.Columns("auto,*,auto", Nk.Icon(Nk.GlyphPerson, 14), text,
                Nk.Link("Change", () => { editor.ReplacingCredentials = true; Draw(); }, "changeCredentials")));
            return column;
        }
        if (editor.ReplacingCredentials && editor.OwnIdentity is { } current)
        {
            column.Children.Add(Nk.Columns("*,auto,auto",
                Nk.Caption($"Now “{current.Label}”. Type a user or pick an identity to replace it."),
                Nk.Link("Keep", () => { editor.KeepCredentials(); Draw(); }, "keepCredentials"),
                Nk.Link("Remove", () => { editor.RemoveIdentity(); Draw(); }, "removeCredentials", "NkAccentDangerBrush")));
        }
        if (editor.Inherited is { } inherited)
            column.Children.Add(Nk.Caption($"Uses “{inherited.Label}” from its group, unless you enter a user here."));
        void Commit()
        {
            editor.CommitCredentials();
            Draw();
        }
        column.Children.Add(Fields.Text(Nk.GlyphPerson, "Username", editor.Username, v => editor.Username = v, "hostUsername", enter: Commit));
        column.Children.Add(Fields.Secret(Nk.GlyphKey, "Password", editor.Password, v => editor.Password = v, "hostPassword", Commit));
        column.Children.Add(Fields.Picker(Nk.GlyphKey, "SSH key", editor.KeyId, c.Vault.SshKeys.Select(k => (k.ItemId(), k.Label)),
            v => { editor.KeyId = v; Draw(); }, id: "hostKey"));
        if (c.Vault.Identities.Count > 0)
            column.Children.Add(Fields.Picker(Nk.GlyphPeople, "Or use an identity", editor.IdentityId,
                c.Vault.Identities.Select(i => (i.ItemId(), $"{i.Label} ({i.Username})")),
                v => { editor.ChooseIdentity(v); Draw(); }, title: "Identity", id: "hostIdentity"));
        return column;
    }

    static TextBlock Heading(string text)
    {
        var heading = Nk.Text(text);
        heading.FontWeight = FontWeights.Medium;
        return heading;
    }

    IEnumerable<UIElement?> SshMore()
    {
        if (editor.Protocol == HostProtocol.Mosh)
            yield return Fields.Text(Nk.GlyphLightning, "Mosh server command", editor.MoshServer ?? "", v => editor.MoshServer = v, "hostMoshServer")
                .Tip("How the host starts mosh-server. Empty runs mosh-server from its PATH.");
        yield return Fields.Toggle(Nk.GlyphPeople, "Agent forwarding", editor.AgentForwarding,
            v => { editor.AgentForwarding = v; Draw(); }, "hostAgentForwarding",
            "This host can use the keys in your SSH agent on this PC. Only for hosts you trust.");
        yield return Fields.Text(Nk.GlyphHeart, "Keepalive, seconds", editor.KeepaliveText, v => editor.KeepaliveText = v, "hostKeepalive");
        yield return StartupSnippet("Typed into every new shell on this host");
        yield return Chain();
        yield return Proxy();
        yield return Environment();
        foreach (var field in Common()) yield return field;
    }

    IEnumerable<UIElement?> TelnetMore()
    {
        yield return StartupSnippet("Typed into every new session on this host");
        yield return Proxy();
        foreach (var field in Common()) yield return field;
    }

    IEnumerable<UIElement?> Common()
    {
        yield return Fields.Picker(Nk.GlyphGlobe, "Character set", editor.Charset, Charsets.Options.Skip(1).Select(o => (o.Id, o.Title)),
            v => editor.Charset = v, noneTitle: "UTF-8", title: "Character set", noneIsChoice: true, id: "hostCharset");
        if (VaultHooks.TerminalThemes?.Invoke() is { Count: > 0 } themes)
            yield return Fields.Picker(Nk.GlyphTerminal, "Terminal theme", editor.TerminalThemeId, themes.Select(t => (t.Id, t.Name)),
                v => editor.TerminalThemeId = v, noneTitle: "Default from Settings", title: "Terminal theme", noneIsChoice: true, id: "hostTheme");
        var logging = editor.SessionLogging switch { true => "on", false => "off", _ => null };
        yield return Fields.Picker(Nk.GlyphNote, "Session log", logging, [("on", "Record sessions"), ("off", "Don’t record")],
            v => editor.SessionLogging = v switch { "on" => true, "off" => false, _ => null },
            noneTitle: "Default from Settings", title: "Session log", noneIsChoice: true, id: "hostSessionLog");
        yield return Fields.Text(Nk.GlyphNote, "Notes", editor.Notes ?? "", v => editor.Notes = v.Length == 0 ? null : v, "hostNotes");
    }

    UIElement StartupSnippet(string help) =>
        Fields.Picker(Nk.GlyphSnippet, "Startup snippet", editor.StartupSnippetId,
            c.Vault.Snippets.Select(s => (s.ItemId(), s.Label.Length == 0 ? SnippetText.Preview(s.Script, 40) : s.Label)),
            v => editor.StartupSnippetId = v, id: "hostStartupSnippet").Tip(help);

    /// The jump hosts in front of this host, in the order they are dialled, and the route.
    UIElement Chain()
    {
        var column = Nk.Column(Nk.SpaceXs, Heading("Jump hosts"));
        var ids = editor.JumpHostIds;
        for (var i = 0; i < ids.Count; i++)
        {
            var index = i;
            var hop = c.Vault.Host(ids[i]);
            var title = Nk.Column(0, Nk.Text(hop?.Label ?? "Missing host"),
                Nk.Text(hop is null ? "" : HostRecordExtensions.AddressText(hop.Address, hop.Port), Nk.FontCaption, "NkTextSecondaryBrush"));
            var up = Nk.IconButton(Nk.GlyphUp, "Move up", () => { editor.MoveJump(index, -1); Draw(); }, $"jumpUp.{i}");
            up.IsEnabled = i > 0;
            var down = Nk.IconButton(Nk.GlyphDown, "Move down", () => { editor.MoveJump(index, 1); Draw(); }, $"jumpDown.{i}");
            down.IsEnabled = i < ids.Count - 1;
            var remove = Nk.IconButton(Nk.GlyphClose, "Remove", () => { editor.RemoveJump(ids[index]); Draw(); }, $"jumpRemove.{i}");
            column.Children.Add(Nk.Columns("auto,*,auto,auto,auto",
                hop is null ? Nk.SymbolBadge(Nk.GlyphWarning, "NkAccentDangerBrush", 24) : Nk.HostBadge(hop, 24), title, up, down, remove));
        }
        var candidates = editor.JumpCandidates;
        if (candidates.Count > 0)
            column.Children.Add(Fields.Picker<string>(Nk.GlyphAdd, ids.Count == 0 ? "None — add a jump host" : "Add a jump host", null,
                candidates.Select(h => (h.ItemId(), h.Label)), v => { if (v is not null) { editor.AddJump(v); Draw(); } },
                noneTitle: null, title: "", id: "hostAddJump"));
        var route = editor.Route;
        if (route.Problem is { } problem)
            column.Children.Add(Nk.Notice(problem, "NkAccentDangerBrush"));
        else if (!route.IsDirect)
        {
            var stops = new List<string>();
            if (route.Proxy is { } proxy) stops.Add($"proxy {proxy.Host}:{proxy.Port}");
            stops.AddRange(route.Hops.Select(h => h.Label));
            stops.Add(editor.Label.Length > 0 ? editor.Label : editor.Address);
            column.Children.Add(Nk.Caption("Route: " + string.Join(" → ", stops)).Id("hostRoute"));
        }
        return column;
    }

    UIElement Proxy()
    {
        var form = editor.Proxy;
        var kinds = new List<(string, string)> { ("socks5", "SOCKS5"), ("http", "HTTP") };
        if (form.Kind == ProxyKind.Other) kinds.Add((form.OtherKind!, ProxyForm.Title(ProxyKind.Other, form.OtherKind)));
        var column = Nk.Column(Nk.SpaceXs, Fields.Picker(Nk.GlyphGlobe, "Proxy", ProxyForm.StoredKind(form.Kind, form.OtherKind), kinds,
            v =>
            {
                editor.Proxy = editor.Proxy.Choose(v switch { "socks5" => ProxyKind.Socks5, "http" => ProxyKind.Http, null => ProxyKind.None, _ => ProxyKind.Other });
                Draw();
            }, noneTitle: "No proxy", title: "Proxy", noneIsChoice: true, id: "hostProxy"));
        if (form.Kind is ProxyKind.Socks5 or ProxyKind.Http)
        {
            var problem = Nk.Caption(form.Problem ?? "", "NkAccentWarningBrush");
            problem.Visibility = form.Problem is null ? Visibility.Collapsed : Visibility.Visible;
            void Set(Func<ProxyForm, ProxyForm> change)
            {
                editor.Proxy = change(editor.Proxy);
                problem.Text = editor.Proxy.Problem ?? "";
                problem.Visibility = editor.Proxy.Problem is null ? Visibility.Collapsed : Visibility.Visible;
            }
            column.Children.Add(Nk.Columns("*,90",
                Fields.Text(null, "Proxy address", form.Host, v => Set(p => p with { Host = v }), "proxyHost"),
                Fields.Text(null, "Port", form.Port, v => Set(p => p with { Port = v }), "proxyPort", "Proxy port")));
            column.Children.Add(Fields.Text(Nk.GlyphPerson, "Proxy username, if any", form.Username, v => Set(p => p with { Username = v }), "proxyUsername", "Proxy username"));
            column.Children.Add(Fields.Secret(Nk.GlyphKey, "Proxy password, if any", form.Password, v => Set(p => p with { Password = v }), "proxyPassword"));
            column.Children.Add(problem);
        }
        return column;
    }

    UIElement Environment()
    {
        var column = Nk.Column(Nk.SpaceXs, Heading("Environment variables"));
        foreach (var row in editor.EnvRows)
        {
            var id = row.Id;
            var problem = Nk.Caption(row.Problem ?? "", "NkAccentWarningBrush");
            problem.Visibility = row.Problem is null ? Visibility.Collapsed : Visibility.Visible;
            void Update(string? name, string? value)
            {
                var current = editor.EnvRows.First(r => r.Id == id);
                editor.UpdateEnvRow(id, name ?? current.Name, value ?? current.Value);
                var updated = editor.EnvRows.First(r => r.Id == id);
                problem.Text = updated.Problem ?? "";
                problem.Visibility = updated.Problem is null ? Visibility.Collapsed : Visibility.Visible;
            }
            column.Children.Add(Nk.Columns("*,*,auto",
                Fields.Text(null, "NAME", row.Name, v => Update(v, null), $"envName.{id}", "Name"),
                Fields.Text(null, "value", row.Value, v => Update(null, v), $"envValue.{id}", "Value"),
                Nk.IconButton(Nk.GlyphClose, "Remove", () => { editor.RemoveEnvRow(id); Draw(); }, $"envRemove.{id}")));
            column.Children.Add(problem);
        }
        column.Children.Add(Nk.Link("Add variable", () => { editor.AddEnvRow(); Draw(); }, "envAdd"));
        return column;
    }
}

/// Group details: name, parent and the identity its hosts inherit. Saves itself too.
static class GroupInspector
{
    public static InspectorPanel Make(VaultContext c, GroupEditor editor)
    {
        var panel = new InspectorPanel(editor.Title, () => c.Inspector.Close());
        void Draw()
        {
            panel.Title = editor.Title;
            panel.SetMenu(editor.IsNew ? null : Nk.Menu(Nk.Item("Remove Group", async () =>
            {
                if (!await Dialogs.Confirm(c.Root, "Delete this group?", "Its hosts stay in the vault.", "Delete")) return;
                if (editor.Remove()) c.Inspector.Close();
                else Draw();
            }, Nk.GlyphDelete, !editor.IsReadOnly, danger: true)));
            panel.SetContent(
                InspectorPanel.Section("General",
                    Fields.Text(Nk.GlyphGroup, "Name", editor.Name, v => editor.Name = v, "groupName"),
                    Fields.Picker(Nk.GlyphUp, "Parent Group", editor.ParentId, editor.ParentChoices.Select(g => (g.ItemId(), g.Name)),
                        v => editor.ParentId = v, id: "groupParent")),
                InspectorPanel.Section("Default credentials",
                    Nk.Caption("Hosts in this group use this identity unless they set their own."),
                    Fields.Picker(Nk.GlyphPerson, "Identity", editor.DefaultIdentityId,
                        c.Vault.Identities.Select(i => (i.ItemId(), $"{i.Label} ({i.Username})")),
                        v => editor.DefaultIdentityId = v, id: "groupIdentity")),
                Nk.FormError(editor.Error));
        }
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(GroupEditor.ItemId) or nameof(GroupEditor.Error)) Draw();
            if (e.PropertyName == nameof(GroupEditor.ItemId)) c.Inspector.Open("group:" + editor.ItemId, panel, editor);
        };
        Draw();
        return panel;
    }
}
