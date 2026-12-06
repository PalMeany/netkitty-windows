using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Forwards;
using NetKitty.Logic.Vault;

namespace NetKitty.App.Vaults;

/// Vaults → Port Forwarding: a card per rule with its state, and an inspector to edit it. Rules
/// sync with the vault; they run only on this PC.
sealed class ForwardsScreen : ScreenBase
{
    ForwardInspector? inspector;

    public ForwardsScreen(VaultContext context) : base(context)
    {
        var menu = new MenuFlyout();
        foreach (var kind in Enum.GetValues<ForwardKind>())
            menu.Items.Add(Nk.Item($"New {kind.Title()} Rule", () => NewRule(kind)));
        var split = Nk.Split("New forwarding", () => NewRule(ForwardKind.Local), menu, "addForward");
        SetToolbar(split, "Search rules", "forwardsSearch");
        addButton = split;
    }

    readonly SplitButton addButton;
    VaultLayout CardLayout => Layout(VaultViewSection.Forwards);
    string? Open => C.Inspector.OpenKey;

    protected override IEnumerable<UIElement?> Build()
    {
        addButton.IsEnabled = C.Vault.Hosts.Count > 0 && !C.Vault.IsViewReadOnly;
        SetTrailing(new ViewControls(VaultViewSection.Forwards, C.Preferences, "forwards", Refresh));
        inspector?.RefreshStatus();
        var rules = ForwardForm.Filter(C.Vault.Forwards, Query, Sort(VaultViewSection.Forwards), id => C.Vault.Host(id)?.Label ?? "");
        var drafting = Open == "forward:new";
        if (C.Vault.Forwards.Count == 0 && !drafting)
        {
            var actions = C.Vault.Hosts.Count > 0 ? new UIElement[] { Nk.Primary("New Forwarding", () => NewRule(ForwardKind.Local), "emptyNewForward") } : [];
            yield return Nk.EmptyState(Nk.GlyphForwards, "Reach a service through a host",
                C.Vault.Hosts.Count == 0 ? "Add a host first, then forward a port through it."
                    : "Local, remote or a SOCKS proxy. Rules sync with your vault; they run only on this PC.", actions);
            yield break;
        }
        if (rules.Count == 0 && !drafting)
        {
            yield return Nk.EmptyState(Nk.GlyphSearch, "No rules match", "Try another name, host or port.");
            yield break;
        }
        var grid = CardGrid.Make(CardLayout, 300);
        if (drafting && inspector is not null)
        {
            var kind = inspector.Editor.Kind;
            grid.Children.Add(new VaultCard(CardLayout, Letter(kind),
                inspector.Editor.Label.Length > 0 ? inspector.Editor.Label : $"New {kind.Title()} Rule", "", "newForwardCard",
                isSelected: true, showsEdit: false, placeholder: true));
        }
        foreach (var rule in rules) grid.Children.Add(Card(rule));
        foreach (var element in Block("Port Forwarding", grid, true)) yield return element;
    }

    static Border Letter(ForwardKind kind)
    {
        var badge = Nk.SymbolBadge(Nk.GlyphForwards);
        badge.Child = new TextBlock
        {
            Text = kind.Letter(),
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Foreground = Nk.B("NkTextOnAccentBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        return badge;
    }

    UIElement Card(PortForwardRecord rule)
    {
        var host = C.Vault.Host(rule.HostId)?.Label ?? "Missing host";
        var card = new VaultCard(CardLayout, Letter(ForwardForm.KindOf(rule)), rule.Label, $"{host} · {ForwardForm.Route(rule)}",
            "forwardCard", isSelected: Open == "forward:" + rule.Id, showsEdit: false, locked: rule.ReadOnly);
        card.Selected += () => Edit(rule);
        var status = C.App.Forwards.Status(rule.ItemId());
        card.ContextFlyout = Nk.Menu(
            Nk.Item("Edit", () => Edit(rule), Nk.GlyphEdit),
            status switch
            {
                ForwardStatus.Connecting => Nk.Item("Cancel", () => C.App.Forwards.Cancel(rule.ItemId()), Nk.GlyphClose),
                ForwardStatus.Running => Nk.Item("Stop", () => C.App.Forwards.Stop(rule.ItemId()), Nk.GlyphStop),
                _ => Nk.Item("Start", () => C.App.Forwards.Start(rule), Nk.GlyphPlay, !rule.ReadOnly),
            },
            Nk.Separator(),
            Nk.Item("Delete", () => Delete(rule), Nk.GlyphDelete, !rule.ReadOnly, danger: true));
        var control = StatusControl(rule);
        var row = Nk.Columns("*,auto", card, control);
        control.Margin = Nk.T(0, 0, Nk.SpaceMd, 0);
        return row;
    }

    /// Start, stop or retry, with the state beside it.
    FrameworkElement StatusControl(PortForwardRecord rule)
    {
        var forwards = C.App.Forwards;
        var id = rule.ItemId();
        var row = Nk.Row(6);
        row.VerticalAlignment = VerticalAlignment.Center;
        Button Chip(string text, Action action, string automation)
        {
            var b = Nk.Neutral(text, action, automation);
            b.MinHeight = 26;
            b.Padding = Nk.T(Nk.SpaceSm, 2);
            return b;
        }
        switch (forwards.Status(id))
        {
            case ForwardStatus.Connecting:
                row.Children.Add(new ProgressRing { IsActive = true, Width = 16, Height = 16 });
                row.Children.Add(Chip("Cancel", () => forwards.Cancel(id), "forwardCancel"));
                break;
            case ForwardStatus.Running running:
                row.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = Nk.B("NkAccentSuccessBrush") });
                row.Children.Add(Nk.Text($"Port {running.Port}", Nk.FontCaption, "NkTextSecondaryBrush"));
                row.Children.Add(Chip("Stop", () => forwards.Stop(id), "forwardStop"));
                break;
            case ForwardStatus.Failed failed:
                row.Children.Add(Nk.Icon(Nk.GlyphWarning, 13, "NkAccentDangerBrush").Tip(failed.Message));
                row.Children.Add(Chip("Retry", () => forwards.Start(rule), "forwardRetry"));
                break;
            default:
                var start = Chip("Start", () => forwards.Start(rule), "forwardStart");
                start.IsEnabled = !rule.ReadOnly;
                row.Children.Add(start);
                break;
        }
        return row;
    }

    async void Delete(PortForwardRecord rule)
    {
        if (!await Dialogs.Confirm(C.Root, "Delete this rule?", "This removes it from every device that syncs with this vault.", "Delete")) return;
        C.App.Forwards.Stop(rule.ItemId());
        if (Open == "forward:" + rule.Id) C.Inspector.Close();
        C.Run(() => C.Vault.Delete(rule.ItemId()));
    }

    void NewRule(ForwardKind kind)
    {
        if (C.Vault.Hosts.FirstOrDefault() is not { } host) return;
        var draft = Drafts.Forward(host.ItemId()) with { Kind = kind.ToString().ToLowerInvariant() };
        Show(new ForwardEditor(C.Vault, draft, startsWizard: true));
    }

    void Edit(PortForwardRecord rule) => Show(new ForwardEditor(C.Vault, rule));

    void Show(ForwardEditor editor)
    {
        inspector = new ForwardInspector(C, editor, Refresh);
        C.Inspector.Open("forward:" + (editor.ItemId ?? "new"), inspector.Panel, editor);
    }
}

/// A rule's details: kind, a picture of the route, and the addresses. A new rule starts as the
/// wizard: the kind first, with the picture, then the fields.
sealed class ForwardInspector
{
    readonly VaultContext c;
    readonly Action refreshCards;
    readonly Border footerSlot = new();
    Border diagramSlot = new();
    Border problemSlot = new();
    Border errorSlot = new();

    public ForwardEditor Editor { get; }
    public InspectorPanel Panel { get; }

    public ForwardInspector(VaultContext context, ForwardEditor editor, Action refreshCards)
    {
        c = context;
        Editor = editor;
        this.refreshCards = refreshCards;
        Panel = new InspectorPanel(editor.Title, () => c.Inspector.Close());
        Panel.SetFooter(footerSlot);
        editor.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(ForwardEditor.ItemId):
                    Panel.Title = editor.Title;
                    c.Inspector.Open("forward:" + editor.ItemId, Panel, editor);
                    Draw();
                    return;
                case nameof(ForwardEditor.Error):
                    errorSlot.Child = Nk.FormError(editor.Error);
                    break;
                case nameof(ForwardEditor.Label):
                    if (editor.IsNew) refreshCards();
                    break;
            }
            diagramSlot.Child = Diagram(editor.Diagram);
            problemSlot.Child = Problem();
            DrawFooter();
        };
        Draw();
    }

    /// The forward's state changed: the footer's button follows it.
    public void RefreshStatus() => DrawFooter();

    void Draw()
    {
        Panel.SetMenu(Editor.IsNew ? null : Nk.Menu(Nk.Item("Delete Rule", async () =>
        {
            if (!await Dialogs.Confirm(c.Root, "Delete this rule?", "This removes it from every device that syncs with this vault.", "Delete")) return;
            c.App.Forwards.Stop(Editor.ItemId!);
            if (Editor.Remove()) c.Inspector.Close();
        }, Nk.GlyphDelete, !Editor.IsReadOnly, danger: true)));
        diagramSlot = new Border { Child = Diagram(Editor.Diagram) };
        problemSlot = new Border { Child = Problem() };
        errorSlot = new Border { Child = Nk.FormError(Editor.Error) };
        Panel.SetContent(Editor.Step switch
        {
            WizardStep.Kind => KindStep(),
            WizardStep.Details => Fields(wizard: true),
            _ => Fields(wizard: false),
        });
        Panel.SetReadOnly(Editor.IsReadOnly);
        DrawFooter();
    }

    UIElement?[] KindStep()
    {
        var summary = Nk.Caption(ForwardWizard.Summary(Editor.Kind)).Id("forwardWizardSummary");
        var picker = KindPicker(() => summary.Text = ForwardWizard.Summary(Editor.Kind));
        return [InspectorPanel.Section(null, StepTitle(WizardStep.Kind, "Select the forwarding type"), picker, diagramSlot, summary)];
    }

    Segmented<ForwardKind> KindPicker(Action? changed = null)
    {
        var picker = new Segmented<ForwardKind>(Enum.GetValues<ForwardKind>().Select(k => (k, k.Title())), Editor.Kind, "forwardKind");
        picker.Changed += k =>
        {
            Editor.Kind = k;
            changed?.Invoke();
            if (Editor.Step != WizardStep.Kind) Draw();
        };
        return picker;
    }

    static UIElement StepTitle(WizardStep step, string title) => Nk.Column(2,
        Nk.Text($"Step {step.Number()} of {ForwardWizard.StepCount}", Nk.FontMicro, "NkTextSecondaryBrush"),
        Nk.Text(title, Nk.FontTitle, semibold: true));

    UIElement?[] Fields(bool wizard)
    {
        var kind = Editor.Kind;
        var shown = Editor.ShowsProblems ? Editor.Problems : new Dictionary<ForwardField, string>();
        UIElement? Under(ForwardField field) => shown.TryGetValue(field, out var p) ? Nk.Caption(p, "NkAccentDangerBrush") : null;
        var sections = new List<UIElement?>
        {
            InspectorPanel.Section(null,
                wizard ? StepTitle(WizardStep.Details, $"{kind.Title()} forwarding") : KindPicker(),
                diagramSlot,
                Vaults.Fields.Text(null, "Label", Editor.Label, v => Editor.Label = v, "forwardLabel"),
                Under(ForwardField.Label),
                Vaults.Fields.Picker(Nk.GlyphServer, "Host to forward through", Editor.HostId.Length == 0 ? null : Editor.HostId,
                    c.Vault.Hosts.Select(h => (h.ItemId(), h.Label)), v => Editor.HostId = v ?? "", noneTitle: null, id: "forwardHost"),
                Under(ForwardField.Host)),
            InspectorPanel.Section(kind == ForwardKind.Remote ? "Listen on the server" : "Listen on this PC",
                Vaults.Fields.Text(Nk.GlyphGlobe, "Bind address", Editor.BindAddress, v => Editor.BindAddress = v, "forwardBind"),
                Under(ForwardField.BindAddress),
                Vaults.Fields.Text(Nk.GlyphNumber, (kind == ForwardKind.Remote ? "Remote port number" : "Local port number") + " *",
                    Editor.BindPort, v => Editor.BindPort = v, "forwardPort"),
                Under(ForwardField.BindPort)),
        };
        if (kind != ForwardKind.Dynamic)
            sections.Add(InspectorPanel.Section(kind == ForwardKind.Remote ? "Forward to, from this PC" : "Forward to, from the host",
                Vaults.Fields.Text(Nk.GlyphGlobe, "Destination address *", Editor.DestAddress, v => Editor.DestAddress = v, "forwardDest"),
                Under(ForwardField.DestAddress),
                Vaults.Fields.Text(Nk.GlyphNumber, "Destination port number *", Editor.DestPort, v => Editor.DestPort = v, "forwardDestPort"),
                Under(ForwardField.DestPort)));
        if (!wizard) sections.Add(problemSlot);
        sections.Add(errorSlot);
        if (!wizard && Editor.IsNew)
        {
            var help = Nk.Column(2, Nk.Caption("Need help setting up the rule?"),
                Nk.Link("Open the Port Forwarding Wizard", () => { Editor.Step = WizardStep.Kind; Draw(); }, "forwardOpenWizard"));
            help.HorizontalAlignment = HorizontalAlignment.Center;
            sections.Add(help);
        }
        return sections.ToArray();
    }

    UIElement? Problem()
    {
        if (Editor.Step is not null || Editor.ShowsProblems || Editor.Problem is not { } problem) return null;
        if (Editor.IsNew && Editor.Label.Length == 0) return null;
        var loud = Editor.Kind == ForwardKind.Dynamic && !ForwardForm.IsLoopback(Editor.BindAddress);
        return Nk.Caption(problem, loud ? "NkAccentDangerBrush" : "NkTextSecondaryBrush");
    }

    void DrawFooter()
    {
        switch (Editor.Step)
        {
            case WizardStep.Kind:
                footerSlot.Child = Nk.Column(Nk.SpaceSm,
                    Nk.Primary("Continue", () => { Editor.Step = WizardStep.Details; Draw(); }, "forwardWizardContinue", wide: true),
                    Nk.Neutral("Skip wizard", () => { Editor.Step = null; Draw(); }, "forwardWizardSkip", wide: true));
                return;
            case WizardStep.Details:
                footerSlot.Child = Nk.Columns("*,*",
                    Nk.Neutral("Back", () => { Editor.Step = WizardStep.Kind; Draw(); }, "forwardWizardBack", wide: true),
                    Nk.Primary("Save Rule", () => { Editor.FinishWizard(); Draw(); }, "forwardWizardSave", wide: true));
                return;
        }
        var forwards = c.App.Forwards;
        var id = Editor.ItemId;
        var status = id is null ? ForwardStatus.StoppedNow : forwards.Status(id);
        switch (status)
        {
            case ForwardStatus.Connecting:
                footerSlot.Child = Nk.Neutral("Cancel", () => forwards.Cancel(id!), "forwardFooterCancel", wide: true);
                break;
            case ForwardStatus.Running running:
                footerSlot.Child = Nk.Neutral($"Stop Forwarding on Port {running.Port}", () => forwards.Stop(id!), "forwardFooterStop", wide: true);
                break;
            case ForwardStatus.Failed failed:
                footerSlot.Child = Nk.Column(Nk.SpaceSm, Nk.Caption(failed.Message, "NkAccentDangerBrush"),
                    Nk.Primary("Retry", Start, "forwardFooterRetry", wide: true));
                break;
            default:
                var start = Nk.Primary("Start", Start, "forwardFooterStart", wide: true);
                start.IsEnabled = Editor.Problem is null && !Editor.IsReadOnly;
                footerSlot.Child = start;
                break;
        }
    }

    /// Saves what is typed and starts the rule, so a new rule starts without waiting.
    void Start()
    {
        Editor.Flush();
        if (Editor.ItemId is { } id && c.Vault.Forward(id) is { } saved) c.App.Forwards.Start(saved);
    }

    /// Three nodes left to right with a link between each pair; the tunnel is the accent line.
    static UIElement Diagram(ForwardDiagram diagram)
    {
        var grid = new Grid { Height = 110, Margin = Nk.T(0, Nk.SpaceXs) };
        for (var i = 0; i < 5; i++)
            // Nodes 68 wide: at 82 the links between them had about 12 px in the inspector
            // and their label ("SSH") was cut to "S…".
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = i % 2 == 0 ? new GridLength(68) : new GridLength(1, GridUnitType.Star), MinWidth = i % 2 == 0 ? 0 : 24 });
        for (var i = 0; i < diagram.Nodes.Count; i++)
        {
            var node = diagram.Nodes[i];
            var glyph = node.Role switch
            {
                NodeRole.ThisPc => Nk.GlyphPc,
                NodeRole.Host => Nk.GlyphServer,
                NodeRole.Destination => Nk.GlyphConnect,
                _ => Nk.GlyphGlobe,
            };
            var square = new Border
            {
                Width = 44,
                Height = 44,
                CornerRadius = new CornerRadius(10),
                Background = Nk.B("NkBgSelectedBrush"),
                BorderBrush = node.Listens ? Nk.B("NkAccentPrimaryBrush") : Nk.Transparent,
                BorderThickness = Nk.T(node.Listens ? 2 : 0),
                Child = Nk.Icon(glyph, 18, "NkTextPrimaryBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            ((FontIcon)square.Child).HorizontalAlignment = HorizontalAlignment.Center;
            var title = Nk.Text(node.Title, Nk.FontCaption);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            var caption = Nk.Text(node.Caption, Nk.FontMicro, "NkTextSecondaryBrush", wrap: true);
            caption.TextAlignment = TextAlignment.Center;
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            var column = Nk.Column(4, square, title, caption);
            Grid.SetColumn(column, i * 2);
            grid.Children.Add(column);
        }
        for (var i = 0; i < diagram.Links.Count; i++)
        {
            var link = diagram.Links[i];
            var line = new Rectangle
            {
                Height = link.IsTunnel ? 3 : 1.5,
                Fill = Nk.B(link.IsTunnel ? "NkAccentPrimaryBrush" : "NkTextTertiaryBrush"),
                RadiusX = 1.5,
                RadiusY = 1.5,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var arrow = Nk.Icon(diagram.FlowsRight ? Nk.GlyphChevronRight : "", 10, link.IsTunnel ? "NkAccentPrimaryBrush" : "NkTextTertiaryBrush");
            arrow.HorizontalAlignment = diagram.FlowsRight ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            var label = Nk.Text(link.Label, Nk.FontMicro, "NkTextSecondaryBrush");
            label.HorizontalAlignment = HorizontalAlignment.Center;
            // The label may run past its short line, as on the Mac, rather than be trimmed.
            label.TextTrimming = TextTrimming.None;
            label.TextWrapping = TextWrapping.NoWrap;
            label.Margin = Nk.T(-20, 0, -20, 0);
            label.VerticalAlignment = VerticalAlignment.Top;
            var cell = new Grid { Height = 44, VerticalAlignment = VerticalAlignment.Top, Margin = Nk.T(2, 0) };
            cell.Children.Add(line);
            cell.Children.Add(arrow);
            cell.Children.Add(label);
            Grid.SetColumn(cell, i * 2 + 1);
            grid.Children.Add(cell);
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grid, diagram.Spoken);
        return grid.Id("forwardIllustration");
    }
}
