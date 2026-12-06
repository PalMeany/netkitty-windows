using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Vault;

namespace NetKitty.App.Vaults;

/// Vaults → Snippets: cards by package, and the snippet's inspector with targets to run on.
sealed class SnippetsScreen : ScreenBase
{
    readonly HashSet<string> tagFilter = [];
    readonly MenuFlyout addMenu = new();
    SnippetEditor? drafting;

    public SnippetsScreen(VaultContext context) : base(context)
    {
        addMenu.Opening += (_, _) =>
        {
            addMenu.Items.Clear();
            addMenu.Items.Add(Nk.Item("New Snippet", () => New(null)));
            var packages = SnippetText.Packages(C.Vault.Snippets);
            if (packages.Count > 0) addMenu.Items.Add(Nk.Separator());
            foreach (var name in packages) addMenu.Items.Add(Nk.Item($"New Snippet in {name}", () => New(name)));
        };
        SetToolbar(Nk.Split("New snippet", () => New(null), addMenu, "newSnippetButton"), "Search snippets", "snippetsSearch");
    }

    VaultLayout CardLayout => Layout(VaultViewSection.Snippets);
    string? Open => C.Inspector.OpenKey;

    protected override IEnumerable<UIElement?> Build()
    {
        SetTrailing(new ViewControls(VaultViewSection.Snippets, C.Preferences, "snippets", Refresh,
            () => VaultListing.AllTags(C.Vault.Snippets, s => s.Tags), tagFilter));
        if (Open != "snippet:new") drafting = null;
        if (C.Vault.Snippets.Count == 0 && drafting is null)
        {
            yield return Nk.EmptyState(Nk.GlyphSnippet, "Create snippets from your commands",
                "Keep the commands you use most, then paste or run them from a terminal’s side panel (Ctrl+.) or on several hosts at once.",
                Nk.Primary("New Snippet", () => New(null), "emptyNewSnippet"));
            yield break;
        }
        var matching = SnippetText.Filter(C.Vault.Snippets, Query);
        var groups = SnippetText.Grouped(VaultListing.Tagged(matching, tagFilter, s => s.Tags), Sort(VaultViewSection.Snippets));
        var draftPackage = drafting is null ? null : Words.Trimmed(drafting.Package);
        var first = true;
        // The new snippet's card goes into its package's section; a section of its own only
        // when no snippet is in that package yet.
        if (drafting is not null && !groups.Any(g => g.Package == draftPackage))
        {
            var grid = CardGrid.Make(CardLayout);
            grid.Children.Add(DraftCard());
            foreach (var e in Block(draftPackage ?? "Snippets", grid, first)) yield return e;
            first = false;
        }
        foreach (var (package, snippets) in groups)
        {
            var grid = CardGrid.Make(CardLayout);
            if (drafting is not null && draftPackage == package) grid.Children.Add(DraftCard());
            foreach (var snippet in snippets) grid.Children.Add(Card(snippet));
            foreach (var e in Block(package ?? "Snippets", grid, first)) yield return e;
            first = false;
        }
        if (first)
            yield return Nk.EmptyState(Nk.GlyphSearch, "No snippets match",
                tagFilter.Count == 0 ? "Try another name, script, package or tag." : "Try another search, or clear the tag filter.");
    }

    VaultCard DraftCard() => new(CardLayout, Nk.SymbolBadge(Nk.GlyphSnippet), "Set a Label or Script…", "", "newSnippetCard",
        isSelected: true, showsEdit: false, placeholder: true);

    VaultCard Card(SnippetRecord snippet)
    {
        var card = new VaultCard(CardLayout, Nk.SymbolBadge(Nk.GlyphSnippet), SnippetText.Title(snippet),
            SnippetText.Preview(snippet.Script, 60), "snippetCard", detail: string.Join(", ", snippet.Tags),
            isSelected: Open == "snippet:" + snippet.Id, locked: snippet.ReadOnly, onEdit: () => Edit(snippet));
        card.Selected += () => Edit(snippet);
        card.ContextFlyout = Nk.Menu(
            Nk.Item("Edit", () => Edit(snippet), Nk.GlyphEdit),
            Nk.Item("Duplicate", () => C.Run(() => C.Vault.Save(snippet with
            {
                Id = null,
                Label = snippet.Label.Length == 0 ? "" : $"{snippet.Label} copy",
            })), Nk.GlyphCopy),
            Nk.Separator(),
            Nk.Item("Delete", () =>
            {
                if (Open == "snippet:" + snippet.Id) C.Inspector.Close();
                C.Run(() => C.Vault.Delete(snippet.ItemId()));
            }, Nk.GlyphDelete, !snippet.ReadOnly, danger: true));
        return card;
    }

    void New(string? package)
    {
        var editor = new SnippetEditor(C.Vault, Drafts.Snippet().WithPackage(package));
        drafting = editor;
        Show(editor);
    }

    void Edit(SnippetRecord snippet) => Show(new SnippetEditor(C.Vault, snippet));

    void Show(SnippetEditor editor)
    {
        var panel = SnippetInspector.Make(C, editor, Edit, () => { if (editor == drafting) Refresh(); });
        C.Inspector.Open("snippet:" + (editor.ItemId ?? "new"), panel, editor);
    }
}

/// A snippet's details: name, package, script and tags, saved as you type, and the hosts to
/// run it on.
static class SnippetInspector
{
    public static InspectorPanel Make(VaultContext c, SnippetEditor editor, Action<SnippetRecord> open, Action draftChanged)
    {
        var panel = new InspectorPanel(editor.Title, () => c.Inspector.Close());
        var run = Nk.Primary(editor.RunTitle, () =>
        {
            editor.Flush();
            var hosts = editor.LiveTargets.Select(id => c.Vault.Host(id)).OfType<HostRecord>().ToList();
            if (VaultHooks.RunSnippet is { } hook) hook(editor.Script, hosts);
            else foreach (var host in hosts) c.Connect(host);
        }, "runSnippet", wide: true);
        panel.SetFooter(run);
        var targetsSlot = new Border();
        var errorSlot = new Border();
        var tagsSlot = new Border();

        void Menu() => panel.SetMenu(editor.IsNew ? null : Nk.Menu(
            Nk.Item("Duplicate", () => { if (editor.Duplicate() is { } copy) open(copy); }, Nk.GlyphCopy),
            Nk.Separator(),
            Nk.Item("Delete Snippet", () =>
            {
                if (editor.Remove()) c.Inspector.Close();
            }, Nk.GlyphDelete, !editor.IsReadOnly, danger: true)));

        void Footer()
        {
            run.Content = editor.RunTitle;
            run.IsEnabled = editor.CanRun;
        }

        void DrawTags() => tagsSlot.Child = Fields.Tags(editor.Tags, t => { editor.AddTag(t); DrawTags(); }, t => { editor.RemoveTag(t); DrawTags(); }, "snippetTags");

        void DrawTargets()
        {
            var column = Nk.Column(Nk.SpaceSm, Nk.Caption("Pick hosts and run the snippet on each, in a tab of its own."));
            foreach (var id in editor.LiveTargets)
            {
                if (c.Vault.Host(id) is not { } host) continue;
                var texts = Nk.Column(0, Nk.Text(host.Label), Nk.Text(host.Address, Nk.FontCaption, "NkTextSecondaryBrush"));
                column.Children.Add(Nk.Columns("auto,*,auto", Nk.HostBadge(host, 24), texts,
                    Nk.IconButton(Nk.GlyphClose, "Remove", () => { editor.RemoveTarget(id); DrawTargets(); Footer(); }, "snippetTargetRemove")));
            }
            var others = c.Vault.Hosts.Where(h => !editor.LiveTargets.Contains(h.ItemId())).ToList();
            var add = Fields.Picker<string>(Nk.GlyphServer, "Add a host", null, others.Select(h => (h.ItemId(), h.Label)),
                v => { if (v is not null) { editor.AddTarget(v); DrawTargets(); Footer(); } }, noneTitle: null, title: "", id: "snippetAddTarget");
            add.IsHitTestVisible = others.Count > 0;
            column.Children.Add(add);
            targetsSlot.Child = column;
        }

        editor.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(SnippetEditor.ItemId):
                    panel.Title = editor.Title;
                    Menu();
                    c.Inspector.Open("snippet:" + editor.ItemId, panel, editor);
                    break;
                case nameof(SnippetEditor.Error):
                    errorSlot.Child = Nk.FormError(editor.Error);
                    break;
                case nameof(SnippetEditor.Label) or nameof(SnippetEditor.Package):
                    if (editor.IsNew) draftChanged();
                    break;
            }
            Footer();
        };

        var packages = SnippetText.Packages(c.Vault.Snippets);
        var packageField = Fields.Text(Nk.GlyphPackage, "Add a Package", editor.Package, v => editor.Package = v, "snippetPackage", "Package");
        UIElement packageRow = packageField;
        if (packages.Count > 0)
        {
            var pick = Nk.IconButton(Nk.GlyphChevronDown, "Existing packages", () => { }, "snippetPackages");
            pick.Flyout = Nk.Menu(packages.Select(name => (MenuFlyoutItemBase)Nk.Item(name, () =>
            {
                editor.Package = name;
                if (FindBox(packageField) is { } box) box.Text = name;
            })).ToArray());
            pick.VerticalAlignment = VerticalAlignment.Bottom;
            packageRow = Nk.Columns("*,auto", packageField, pick);
        }

        Menu();
        DrawTags();
        DrawTargets();
        Footer();
        panel.SetContent(
            InspectorPanel.Section(null,
                Fields.Text(null, "Action description", editor.Label, v => editor.Label = v, "snippetLabel"),
                packageRow,
                Fields.Multiline("Script *", editor.Script, v => editor.Script = v, "snippetScript"),
                tagsSlot),
            InspectorPanel.Section("Targets for execution", targetsSlot),
            errorSlot);
        panel.SetReadOnly(editor.IsReadOnly);
        return panel;
    }

    static TextBox? FindBox(DependencyObject root) => root switch
    {
        TextBox box => box,
        Panel panel => panel.Children.Select(FindBox).FirstOrDefault(b => b is not null),
        Border { Child: { } child } => FindBox(child),
        _ => null,
    };
}
