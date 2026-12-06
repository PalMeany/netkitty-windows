using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NetKitty.Logic.Terminal;
using NetKitty.Logic.Workspace;
using Windows.ApplicationModel.DataTransfer;

namespace NetKitty.App.Terminal;

/// A terminal tab: its panes in their splits, the broadcast bar and the side panel, as the
/// session tab content on the Mac. Owner: terminal.
///
/// Use `TerminalView.For(model)` to show a tab: it hands back the same view each time, so
/// switching tabs keeps the terminals as they were. A pane view made again (as after a move
/// to another tab) redraws from the pane's recent output.
public sealed partial class TerminalView : UserControl
{
    static readonly ConditionalWeakTable<TerminalTabModel, TerminalView> Views = new();
    /// Pane views by pane, so a pane moved to another tab keeps its view.
    static readonly Dictionary<Guid, TerminalPaneView> PaneViews = [];

    public TerminalTabModel Model { get; }
    readonly TerminalHub hub;
    TerminalSidePanelView? sidePanel;

    /// The view for a tab, made once.
    public static TerminalView For(TerminalTabModel model) => Views.GetValue(model, m => new TerminalView(m));

    public TerminalView(TerminalTabModel model)
    {
        Model = model;
        hub = App.Model.Terminal;
        InitializeComponent();
        Views.AddOrUpdate(model, this);
        Panes.Tab = model;
        Loaded += (_, _) =>
        {
            model.PropertyChanged += TabChanged;
            model.Panes.CollectionChanged += PanesChanged;
            hub.Panel.PropertyChanged += PanelChanged;
            SyncPanes();
            Refresh();
            FocusPane();
        };
        Unloaded += (_, _) =>
        {
            model.PropertyChanged -= TabChanged;
            model.Panes.CollectionChanged -= PanesChanged;
            hub.Panel.PropertyChanged -= PanelChanged;
        };
    }

    void TabChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TerminalTabModel.LayoutVersion) or nameof(TerminalTabModel.Note) or nameof(TerminalTabModel.Broadcast))
        {
            Refresh();
            Panes.InvalidateArrange();
            Panes.InvalidateMeasure();
        }
        if (e.PropertyName is nameof(TerminalTabModel.Focused)) FocusPane();
    }

    void PanesChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncPanes();

    void PanelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TerminalSidePanel.Page) or nameof(TerminalSidePanel.IsOpen)) RefreshSidePanel();
    }

    /// One pane view per pane, made the first time and kept while the pane lives.
    void SyncPanes()
    {
        var ids = Model.Panes.Select(p => p.Id).ToHashSet();
        foreach (var gone in Panes.PaneIds.Where(id => !ids.Contains(id)).ToList()) Panes.RemovePane(gone);
        foreach (var pane in Model.Panes)
        {
            if (!PaneViews.TryGetValue(pane.Id, out var view))
            {
                view = new TerminalPaneView(pane, Model, hub);
                PaneViews[pane.Id] = view;
                pane.Closed += () => PaneViews.Remove(pane.Id);
            }
            if (view.Parent is NetKitty.App.Workspace.PaneLayoutPanel other && !ReferenceEquals(other, Panes)) other.RemovePane(pane.Id);
            view.MoveTo(Model);
            view.ShortcutPressed -= OnShortcut;
            view.ShortcutPressed += OnShortcut;
            view.CloseRequested -= OnPaneClose;
            view.CloseRequested += OnPaneClose;
            Panes.SetPane(pane.Id, view);
        }
        Refresh();
    }

    TerminalPaneView? FocusedView => PaneViews.GetValueOrDefault(Model.Focused.Id);

    void FocusPane()
    {
        foreach (var view in Model.Panes.Select(p => PaneViews.GetValueOrDefault(p.Id))) view?.Refresh();
        FocusedView?.Terminal.FocusTerminal();
        hub.Panel.ActivePaneChanged();
    }

    void Refresh()
    {
        var theme = hub.Theme(Model.Focused, ActualTheme == ElementTheme.Dark);
        var chrome = TerminalChrome.Derive(theme);
        Root.Background = Solid(chrome.Terminal);

        var live = Model.Panes.Count(p => p.IsLive);
        BroadcastBar.Visibility = Model.Broadcast ? Visibility.Visible : Visibility.Collapsed;
        BroadcastBar.Background = Solid(chrome.Surface);
        BroadcastIcon.Foreground = Solid(chrome.Warning);
        BroadcastText.Foreground = Solid(chrome.Text);
        BroadcastText.Text = $"Broadcast: typing goes to all {Model.Panes.Count} panes" + (live < Model.Panes.Count ? $" ({live} connected)" : "");

        NoteBar.Visibility = Model.Note is null ? Visibility.Collapsed : Visibility.Visible;
        NoteText.Text = Model.Note ?? "";
        foreach (var view in Model.Panes.Select(p => PaneViews.GetValueOrDefault(p.Id))) view?.Refresh();
        RefreshSidePanel();
    }

    void RefreshSidePanel()
    {
        if (hub.Panel.IsOpen && sidePanel is null)
        {
            sidePanel = new TerminalSidePanelView(hub);
            SidePanelHost.Child = sidePanel;
        }
        SidePanelHost.Visibility = hub.Panel.IsOpen ? Visibility.Visible : Visibility.Collapsed;
        sidePanel?.Refresh();
    }

    static SolidColorBrush Solid(uint rgb) =>
        new(Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    // ---- Commands ----

    void OnShortcut(TerminalPaneView source, string name)
    {
        switch (name)
        {
            case "split-right": Model.SplitFocused(SplitAxis.Horizontal); break;
            case "split-down": Model.SplitFocused(SplitAxis.Vertical); break;
            case "focus-left": Model.Focus(PaneDirection.Left); break;
            case "focus-right": Model.Focus(PaneDirection.Right); break;
            case "focus-up": Model.Focus(PaneDirection.Up); break;
            case "focus-down": Model.Focus(PaneDirection.Down); break;
            case "broadcast": Model.Broadcast = !Model.Broadcast; break;
            case "maximize-pane": Model.ToggleZoom(); break;
            case "save-workspace": _ = SaveWorkspace(); break;
            case "close-tab":
                if (Model.IsSplit) ClosePane(Model.Focused);
                else hub.RaiseAppShortcut(name);
                break;
            default:
                hub.RaiseAppShortcut(name);
                break;
        }
    }

    void OnPaneClose(TerminalPaneView view)
    {
        if (Model.IsSplit) ClosePane(view.Pane);
        else hub.RaiseAppShortcut("close-tab");
    }

    void ClosePane(TerminalSessionModel pane)
    {
        hub.Multiplayer.ShareFor(pane.Id)?.Stop("The terminal was closed.");
        Model.Remove(pane.Id);
    }

    void OnStopBroadcast(object sender, RoutedEventArgs e)
    {
        Model.Broadcast = false;
        FocusedView?.Terminal.FocusTerminal();
    }

    void OnDismissNote(object sender, RoutedEventArgs e) => Model.Note = null;

    /// Ctrl+Shift+S: names the tab's layout and saves it as a workspace.
    public async Task SaveWorkspace()
    {
        var name = new TextBox { Text = Model.SuggestedWorkspaceName, SelectionStart = 0 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(name, "workspaceName");
        name.SelectAll();
        var error = new TextBlock { Foreground = (Brush)Application.Current.Resources["NkAccentDangerBrush"], TextWrapping = TextWrapping.Wrap };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Save as Workspace",
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = "Saves which hosts open in which panes. Sessions are not saved.", TextWrapping = TextWrapping.Wrap },
                    name, error,
                },
            },
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (hub.SaveWorkspace(Model, name.Text) is { } problem)
            {
                error.Text = problem;
                args.Cancel = true;
            }
        };
        await dialog.ShowAsync();
        FocusedView?.Terminal.FocusTerminal();
    }

    // ---- Drag to split ----

    PaneDragPayload? dragging;

    async void OnDragOver(object sender, DragEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            dragging = e.DataView.Contains(StandardDataFormats.Text)
                ? PaneDragPayload.FromText(await e.DataView.GetTextAsync())
                : null;
            if (dragging is not { } payload || !Accepts(payload))
            {
                e.AcceptedOperation = DataPackageOperation.None;
                Panes.ShowDrop(null);
                return;
            }
            var at = Panes.DropAt(e.GetPosition(Panes), payload.AllowsCenter);
            if (at is not { } drop || (payload.Kind == PaneDragKind.Pane && drop.Pane == payload.Id))
            {
                e.AcceptedOperation = DataPackageOperation.None;
                Panes.ShowDrop(null);
                return;
            }
            e.AcceptedOperation = DataPackageOperation.Move;
            e.DragUIOverride.Caption = drop.Target.IsCenter ? "Swap Panes" : $"Split {drop.Target.Edge}";
            Panes.ShowDrop(drop.Target.Highlight(drop.Frame), (Brush)Application.Current.Resources["NkAccentPrimaryBrush"]);
        }
        finally
        {
            deferral.Complete();
        }
    }

    bool Accepts(PaneDragPayload payload) => payload.Kind switch
    {
        // A pane moves within its own split tab.
        PaneDragKind.Pane => Model.Contains(payload.Id) && Model.IsSplit,
        // Another tab's panes join this one while they fit.
        _ => hub.FindTab(payload.Id) is { } other && Model.Accepts(other),
    };

    void OnDragLeave(object sender, DragEventArgs e) => Panes.ShowDrop(null);

    void OnDrop(object sender, DragEventArgs e)
    {
        Panes.ShowDrop(null);
        if (dragging is not { } payload || !Accepts(payload)) return;
        if (Panes.DropAt(e.GetPosition(Panes), payload.AllowsCenter) is not { } drop) return;
        if (payload.Kind == PaneDragKind.Pane)
        {
            if (drop.Pane == payload.Id) return;
            if (drop.Target.IsCenter) Model.Swap(payload.Id, drop.Pane);
            else Model.Move(payload.Id, drop.Pane, drop.Target.Edge!.Value);
            return;
        }
        if (hub.FindTab(payload.Id) is not { } other || drop.Target.Edge is not { } edge) return;
        if (Model.Absorb(other, drop.Pane, edge)) hub.RemoveTab?.Invoke(other);
    }
}
