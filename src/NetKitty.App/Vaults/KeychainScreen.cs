using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Vault;

namespace NetKitty.App.Vaults;

/// Vaults → Keychain: keys and identities as cards, as Termius shows them, and an inspector.
sealed class KeychainScreen : ScreenBase
{
    public KeychainScreen(VaultContext context) : base(context)
    {
        var menu = Nk.Menu(
            Nk.Item("Generate Key…", () => NewKey(false), Nk.GlyphKey),
            Nk.Item("Import Key…", () => NewKey(true), Nk.GlyphImport));
        var left = Nk.Row(Nk.SpaceSm,
            Nk.Split("New key", () => NewKey(false), menu, "addKey"),
            Nk.Toolbar(Nk.GlyphIdentity, "Identity", () => OpenIdentity(Drafts.Identity()), "addIdentity"));
        SetToolbar(left, "Search keys and identities", "keychainSearch");
    }

    VaultLayout CardLayout => Layout(VaultViewSection.Keychain);
    string? Open => C.Inspector.OpenKey;

    protected override IEnumerable<UIElement?> Build()
    {
        SetTrailing(new ViewControls(VaultViewSection.Keychain, C.Preferences, "keychain", Refresh));
        var sort = Sort(VaultViewSection.Keychain);
        var keys = KeychainListing.Keys(C.Vault.SshKeys, Query, sort);
        var identities = KeychainListing.Identities(C.Vault.Identities, Query, sort);
        var newKey = Open is "key:generate" or "key:import";
        var newIdentity = Open == "identity:new";
        if (C.Vault.SshKeys.Count == 0 && C.Vault.Identities.Count == 0 && Open is null)
        {
            yield return Nk.EmptyState(Nk.GlyphKey, "Keep your keys and identities here",
                "Keys are encrypted in your vault and sync to your devices. An identity is a username with a key or a password.",
                Nk.Primary("Generate Key", () => NewKey(false), "emptyGenerateKey"),
                Nk.Neutral("Import Key", () => NewKey(true), "emptyImportKey"));
            yield break;
        }
        var first = true;
        if (keys.Count > 0 || newKey)
        {
            var grid = CardGrid.Make(CardLayout);
            if (newKey)
                grid.Children.Add(new VaultCard(CardLayout, Nk.SymbolBadge(Nk.GlyphKey), Open == "key:import" ? "Import a key…" : "Name the new key…",
                    Open == "key:import" ? "Type unknown" : "New key", "newKeyCard", isSelected: true, showsEdit: false, placeholder: true));
            foreach (var key in keys) grid.Children.Add(KeyCard(key));
            foreach (var element in Block("Keys", grid, first)) yield return element;
            first = false;
        }
        if (identities.Count > 0 || newIdentity)
        {
            var grid = CardGrid.Make(CardLayout);
            if (newIdentity)
                grid.Children.Add(new VaultCard(CardLayout, Nk.SymbolBadge(Nk.GlyphIdentity), "Set a Label…", "username", "newIdentityCard",
                    isSelected: true, showsEdit: false, placeholder: true));
            foreach (var identity in identities) grid.Children.Add(IdentityCard(identity));
            foreach (var element in Block("Identities", grid, first)) yield return element;
            first = false;
        }
        if (first)
            yield return Nk.EmptyState(Nk.GlyphSearch, "Nothing matches", "Try another key or identity name, or a username.");
    }

    VaultCard KeyCard(SshKeyRecord key)
    {
        var card = new VaultCard(CardLayout, Nk.SymbolBadge(KeychainListing.IsSecurityKey(key) ? Nk.GlyphFido : Nk.GlyphKey), key.Label,
            KeychainListing.KeySubtitle(key), "keyCard", detail: KeychainListing.ShortFingerprint(key.FingerprintSha256),
            isSelected: Open == "key:" + key.Id, locked: key.ReadOnly, onEdit: () => OpenKey(key));
        card.Selected += () => OpenKey(key);
        card.ContextFlyout = Nk.Menu(
            Nk.Item("Copy Public Key", () => Nk.CopyText(key.PublicOpenssh), Nk.GlyphCopy),
            Nk.Item("Edit", () => OpenKey(key), Nk.GlyphEdit),
            Nk.Separator(),
            Nk.Item("Delete…", () => DeleteKey(key), Nk.GlyphDelete, !key.ReadOnly, danger: true));
        return card;
    }

    VaultCard IdentityCard(IdentityRecord identity)
    {
        var card = new VaultCard(CardLayout, Nk.SymbolBadge(Nk.GlyphIdentity), identity.Label,
            KeychainListing.IdentitySubtitle(identity, C.Vault.SshKey(identity.SshKeyId)?.Label), "identityCard",
            detail: KeychainListing.HostCountText(KeychainListing.HostCount(identity.ItemId(), C.Vault)),
            isSelected: Open == "identity:" + identity.Id, locked: identity.ReadOnly, onEdit: () => OpenIdentity(identity));
        card.Selected += () => OpenIdentity(identity);
        card.ContextFlyout = Nk.Menu(
            Nk.Item("Edit", () => OpenIdentity(identity), Nk.GlyphEdit),
            Nk.Separator(),
            Nk.Item("Delete…", () => DeleteIdentity(identity), Nk.GlyphDelete, !identity.ReadOnly, danger: true));
        return card;
    }

    async void DeleteKey(SshKeyRecord key)
    {
        if (!await Dialogs.Confirm(C.Root, "Delete this key?", "Servers that trust only this key will stop accepting you.", "Delete")) return;
        if (Open == "key:" + key.Id) C.Inspector.Close();
        C.Run(() => C.Vault.Delete(key.ItemId()));
    }

    async void DeleteIdentity(IdentityRecord identity)
    {
        if (!await Dialogs.Confirm(C.Root, "Delete this identity?", "Hosts that use it will have no identity until you choose another.", "Delete")) return;
        if (Open == "identity:" + identity.Id) C.Inspector.Close();
        C.Run(() => C.Vault.Delete(identity.ItemId()));
    }

    // MARK: Inspectors

    void NewKey(bool importing)
    {
        var form = new NewKeyForm(C.Vault, importing);
        C.Inspector.Open(importing ? "key:import" : "key:generate", NewKeyInspector.Make(C, form, key =>
        {
            if (key is null) C.Inspector.Close();
            else OpenKey(key);
        }));
    }

    void OpenKey(SshKeyRecord key)
    {
        var editor = new KeyEditor(C.Vault, key);
        C.Inspector.Open("key:" + key.Id, KeyInspector.Make(C, editor), editor);
    }

    void OpenIdentity(IdentityRecord identity)
    {
        var editor = new IdentityEditor(C.Vault, identity);
        C.Inspector.Open("identity:" + (identity.Id ?? "new"), IdentityInspector.Make(C, editor), editor);
    }
}

/// A key: its name, type and fingerprint, the public half to copy, and its certificate. The
/// private half is never shown.
static class KeyInspector
{
    public static InspectorPanel Make(VaultContext c, KeyEditor editor)
    {
        var panel = new InspectorPanel("Key", () => c.Inspector.Close());
        var errorSlot = new Border();
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(KeyEditor.Error)) errorSlot.Child = Nk.FormError(editor.Error);
        };
        panel.SetMenu(Nk.Menu(Nk.Item("Delete Key", async () =>
        {
            if (!await Dialogs.Confirm(c.Root, "Delete this key?", "Servers that trust only this key will stop accepting you.", "Delete")) return;
            if (editor.Remove()) c.Inspector.Close();
        }, Nk.GlyphDelete, !editor.IsReadOnly, danger: true)));
        var key = editor.Current;
        var certificate = new Border();
        void DrawCertificate() => certificate.Child = CertificateSection.Make(c, editor.Current, DrawCertificate);
        DrawCertificate();
        panel.SetContent(
            InspectorPanel.Section(null,
                Nk.Columns("auto,*", Nk.SymbolBadge(Nk.GlyphKey, size: Nk.FieldHeight),
                    Fields.Text(null, "Label", editor.Label, v => editor.Label = v, "keyLabel")),
                Fields.Detail("Type", editor.TypeText)),
            InspectorPanel.Section("Fingerprint", Nk.Text(key.FingerprintSha256, Nk.FontCaption, "NkTextSecondaryBrush", wrap: true, mono: true, select: true)),
            InspectorPanel.Section("Public key",
                Nk.Text(key.PublicOpenssh, Nk.FontMicro, "NkTextSecondaryBrush", wrap: true, mono: true, select: true),
                Nk.Caption("Add it to ~/.ssh/authorized_keys on a server to sign in with this key.", "NkTextTertiaryBrush")),
            certificate,
            errorSlot);
        Button? copy = null;
        copy = Nk.Primary("Copy Public Key", async () =>
        {
            Nk.CopyText(editor.Current.PublicOpenssh);
            copy!.Content = "Copied";
            await Task.Delay(2000);
            copy.Content = "Copy Public Key";
        }, "copyPublicKey", wide: true);
        panel.SetFooter(copy);
        return panel;
    }
}

/// A key's OpenSSH certificate: its facts when one is attached, with Replace and Remove, or a
/// place to paste or choose one. Signing in tries the certificate first.
static class CertificateSection
{
    public static UIElement Make(VaultContext c, SshKeyRecord key, Action redraw, bool editing = false)
    {
        var errorSlot = new Border();
        var children = new List<UIElement?>();
        Border? section = null;
        void Swap(UIElement replacement)
        {
            if (section?.Parent is Border host) host.Child = replacement;
        }
        if (key.CertificateOpenssh is { } attached && !editing)
        {
            children.AddRange(Facts(attached));
            var replace = Nk.Neutral("Replace…", () => Swap(Make(c, key, redraw, editing: true)), "replaceCertificate", wide: true);
            var remove = Nk.Neutral("Remove", () =>
            {
                try
                {
                    c.Vault.SetCertificate(key.ItemId(), null);
                    redraw();
                }
                catch (Exception e) { errorSlot.Child = Nk.FormError(ErrorText.Display(e)); }
            }, "removeCertificate", wide: true, danger: true);
            var row = Nk.Columns("*,*", replace, remove);
            row.IsHitTestVisible = !key.ReadOnly;
            children.Add(row);
        }
        else
        {
            var text = "";
            var preview = new Border();
            children.Add(Nk.Caption("Attach the key’s OpenSSH certificate, the -cert.pub file, to sign in to servers that trust its CA."));
            var box = Fields.Multiline("Paste the certificate, or choose its file", "", v =>
            {
                text = v;
                preview.Child = Preview(v);
            }, "certificateText", 90);
            box.IsReadOnly = key.ReadOnly;
            children.Add(box);
            children.Add(preview);
            var choose = Nk.Neutral("Choose File…", async () =>
            {
                try
                {
                    if (await FilePicker.ChooseText(c.Root, ChosenFile.KeyLimit, ".pub") is { } file) box.Text = file.Text;
                }
                catch (Exception e) { errorSlot.Child = Nk.FormError(ErrorText.Display(e)); }
            }, "chooseCertificateFile", wide: true);
            var attach = Nk.Primary("Attach", () =>
            {
                try
                {
                    c.Vault.SetCertificate(key.ItemId(), text.Trim());
                    redraw();
                }
                catch (Exception e) { errorSlot.Child = Nk.FormError(ErrorText.Display(e)); }
            }, "attachCertificate", wide: true);
            children.Add(Nk.Columns("*,*", choose, attach));
        }
        children.Add(errorSlot);
        section = InspectorPanel.Section("Certificate", children.ToArray());
        return section;
    }

    static IEnumerable<UIElement> Facts(string certificate)
    {
        SshCertificateFacts facts;
        try { facts = NetkittyFfiMethods.InspectSshCertificate(certificate); }
        catch (Exception)
        {
            return [Nk.Notice("The attached certificate can’t be read. Replace or remove it.", "NkAccentDangerBrush")];
        }
        var summary = new CertificateSummary(facts);
        var valid = summary.State == CertificateSummary.CertState.Valid;
        var items = new List<UIElement>
        {
            Nk.Row(Nk.SpaceXs, Nk.Icon(valid && facts.IsUserCertificate ? Nk.GlyphCertificate : Nk.GlyphWarning, 13,
                valid ? "NkAccentPrimaryBrush" : "NkAccentWarningBrush"), Nk.Text(summary.TypeName)),
            Fields.Detail("Principals", summary.Principals),
            Fields.Detail("Valid", summary.Validity()),
        };
        if (facts.KeyId.Length > 0) items.Add(Fields.Detail("ID", facts.KeyId));
        items.Add(Nk.Column(2, Nk.Caption("Signed by CA"), Nk.Text(facts.CaFingerprintSha256, Nk.FontMicro, "NkTextSecondaryBrush", wrap: true, mono: true, select: true)));
        if (summary.Warning() is { } warning)
            items.Add(Nk.Notice(warning, summary.State == CertificateSummary.CertState.Expired ? "NkAccentDangerBrush" : "NkAccentWarningBrush").Id("certificateWarning"));
        return items;
    }

    static UIElement? Preview(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0) return null;
        try
        {
            var summary = new CertificateSummary(NetkittyFfiMethods.InspectSshCertificate(trimmed));
            var column = Nk.Column(2, Nk.Caption($"{summary.TypeName} · {summary.Principals} · {summary.Validity()}"));
            if (summary.Warning() is { } warning) column.Children.Add(Nk.Notice(warning));
            return column;
        }
        catch (Exception)
        {
            return Nk.Notice("This is not an OpenSSH certificate.", "NkAccentDangerBrush");
        }
    }
}

/// An identity: a username with a key or a password. Saved as you type.
static class IdentityInspector
{
    public static InspectorPanel Make(VaultContext c, IdentityEditor editor)
    {
        var panel = new InspectorPanel(editor.Title, () => c.Inspector.Close());
        var errorSlot = new Border();
        var usage = Nk.Caption(editor.UsageText ?? "");
        void Menu() => panel.SetMenu(editor.IsNew ? null : Nk.Menu(Nk.Item("Delete Identity", async () =>
        {
            if (!await Dialogs.Confirm(c.Root, "Delete this identity?", "Hosts that use it will have no identity until you choose another.", "Delete")) return;
            if (editor.Remove()) c.Inspector.Close();
        }, Nk.GlyphDelete, !editor.IsReadOnly, danger: true)));
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IdentityEditor.Error)) errorSlot.Child = Nk.FormError(editor.Error);
            if (e.PropertyName == nameof(IdentityEditor.ItemId))
            {
                panel.Title = editor.Title;
                usage.Text = editor.UsageText ?? "";
                Menu();
                c.Inspector.Open("identity:" + editor.ItemId, panel, editor);
            }
        };
        Menu();
        panel.SetContent(
            InspectorPanel.Section(null,
                Fields.Text(null, "Label", editor.Label, v => editor.Label = v, "identityLabel"),
                Fields.Text(Nk.GlyphPerson, "Username", editor.Username, v => editor.Username = v, "identityUsername"),
                Fields.Secret(Nk.GlyphLock, "Password, or leave it to be asked", editor.Password, v => editor.Password = v, "identityPassword"),
                Fields.Picker(Nk.GlyphKey, "SSH key", editor.SshKeyId, c.Vault.SshKeys.Select(k => (k.ItemId(), k.Label)),
                    v => editor.SshKeyId = v, id: "identityKey")),
            usage,
            Nk.Caption("Anything you leave out, NetKitty asks for when connecting.", "NkTextTertiaryBrush"),
            errorSlot);
        panel.SetReadOnly(editor.IsReadOnly);
        return panel;
    }
}

/// Making a key, or bringing one in, in the inspector rather than a dialog, as Termius does.
static class NewKeyInspector
{
    public static InspectorPanel Make(VaultContext c, NewKeyForm form, Action<SshKeyRecord?> done)
    {
        var panel = new InspectorPanel(form.Title, () =>
        {
            form.Forget();
            done(null);
        });
        var save = Nk.Primary(form.SaveTitle, async () =>
        {
            if (await form.Save() is { } id) done(c.Vault.SshKey(id));
        }, "saveKey", wide: true);
        save.IsEnabled = form.CanSave;
        panel.SetFooter(save);
        var status = new Border();
        var errorSlot = new Border();

        void DrawStatus()
        {
            var column = Nk.Column(Nk.SpaceXs);
            column.Children.Add(form.StatusIsProblem
                ? Nk.Notice(form.Status, "NkAccentDangerBrush")
                : Nk.Text(form.Status, Nk.FontMicro, form.Facts is null ? "NkTextTertiaryBrush" : "NkTextSecondaryBrush", wrap: true, mono: form.Facts is not null, select: true));
            if (form.Facts is not null && form.Format.ConversionNote() is { } note)
                column.Children.Add(Nk.Notice(note, "NkTextSecondaryBrush", Nk.GlyphSync).Id("keyConversionNote"));
            status.Child = column;
        }

        void Draw()
        {
            panel.Title = form.Title;
            var sections = new List<UIElement?>();
            var mode = new Segmented<bool>([(false, "Generate"), (true, "Import")], form.Importing, "keyMode");
            mode.Changed += v => { form.Importing = v; Draw(); };
            var top = new List<UIElement?> { mode, Fields.Text(null, "Label", form.Label, v => form.Label = v, "keyLabel") };
            if (!form.Importing)
            {
                if (form.TokensSupported)
                {
                    var where = new Segmented<bool>([(false, "In the vault"), (true, "Security key (FIDO2)")], form.OnToken, "keyWhere");
                    where.Changed += v => { form.OnToken = v; Draw(); };
                    top.Add(where);
                }
                else
                {
                    top.Add(Nk.Caption("Security keys (FIDO2) are not available in this build of NetKitty for Windows.", "NkTextTertiaryBrush").Id("securityKeyUnavailable"));
                }
                if (form.OnToken && form.TokensSupported)
                {
                    var type = new Segmented<SecurityKeyType>([(SecurityKeyType.Ed25519, SecurityKeyType.Ed25519.Title()), (SecurityKeyType.EcdsaP256, SecurityKeyType.EcdsaP256.Title())],
                        form.TokenType, "securityKeyType");
                    type.Changed += v => { form.TokenType = v; Draw(); };
                    top.Add(Nk.Caption("Type"));
                    top.Add(type);
                    top.Add(Nk.Caption(form.TokenType.Note()));
                    top.Add(Fields.Toggle(Nk.GlyphLock, "Require PIN", form.RequirePin, v => { form.RequirePin = v; Draw(); }, "securityKeyRequirePin",
                        "Asks for the key’s PIN every time it signs in."));
                    top.Add(Nk.Caption("The private key stays on the security key; the vault keeps a handle that only works with it. Plug in one key, then Generate, and touch it when asked.", "NkTextTertiaryBrush"));
                }
                else
                {
                    var family = new Segmented<KeyFamily>(Enum.GetValues<KeyFamily>().Select(f => (f, f.Title())), form.Type.Family(), "keyFamily");
                    family.Changed += f => { form.Type = f.Types()[0]; Draw(); };
                    top.Add(family);
                    if (form.Type.Family().Types().Length > 1)
                    {
                        var size = new Segmented<SshKeyType>(form.Type.Family().Types().Select(t => (t, t.SizeTitle())), form.Type, "keySize");
                        size.Changed += t => { form.Type = t; Draw(); };
                        top.Add(size);
                    }
                    top.Add(Nk.Caption(form.Type.Family().Note()));
                    top.Add(Nk.Caption("It is encrypted in your vault and syncs to your devices.", "NkTextTertiaryBrush"));
                }
            }
            sections.Add(InspectorPanel.Section(null, top.ToArray()));
            if (form.Importing)
            {
                status = new Border();
                var box = Fields.Multiline("Paste the private key here", form.PrivateKey, v => form.PrivateKey = v, "keyText", 140);
                var choose = Nk.Neutral("Choose File…", async () =>
                {
                    try
                    {
                        if (await FilePicker.ChooseText(c.Root, ChosenFile.KeyLimit) is { } file)
                        {
                            form.Read(file.Name, file.Text);
                            Draw();
                        }
                    }
                    catch (Exception e) { form.Error = ErrorText.Display(e); }
                }, "chooseKeyFile", wide: true);
                sections.Add(InspectorPanel.Section("Private key", box, choose,
                    Fields.Secret(Nk.GlyphLock, "Passphrase, if it has one", form.Passphrase, v => form.Passphrase = v, "keyPassphrase"),
                    status));
                DrawStatus();
            }
            sections.Add(errorSlot);
            panel.SetContent(sections.ToArray());
        }

        form.PropertyChanged += (_, e) =>
        {
            save.IsEnabled = form.CanSave;
            save.Content = form.SaveTitle;
            panel.SetReadOnly(form.Working);
            switch (e.PropertyName)
            {
                case nameof(NewKeyForm.Facts) or nameof(NewKeyForm.Checked):
                    DrawStatus();
                    break;
                case nameof(NewKeyForm.Error):
                    errorSlot.Child = Nk.FormError(form.Error);
                    break;
            }
        };
        Draw();
        return panel;
    }
}
