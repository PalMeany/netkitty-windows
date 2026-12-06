using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NetKitty.Logic.Terminal;
using NetKitty.Logic.Workspace;
using Windows.Foundation;

namespace NetKitty.App.Workspace;

/// Lays a tab's panes out in their nested splits, as `NKWorkspaceLayout` on the Mac: each
/// pane in its frame, a draggable divider in each gap (double-click evens the split), the
/// zoomed pane over everything, and the drop zone while a pane or tab is dragged over.
public sealed partial class PaneLayoutPanel : Panel
{
    readonly Dictionary<Guid, UIElement> panes = [];
    readonly Dictionary<string, DividerHandle> dividers = [];
    readonly Border dropHighlight = new() { Visibility = Visibility.Collapsed, IsHitTestVisible = false, BorderThickness = new Thickness(2) };
    TerminalTabModel? tab;

    public PaneLayoutPanel()
    {
        Children.Add(dropHighlight);
        AutomationProperties.SetAutomationId(this, "paneLayout");
    }

    public TerminalTabModel? Tab
    {
        get => tab;
        set
        {
            tab = value;
            InvalidateArrange();
        }
    }

    public void SetPane(Guid id, UIElement view)
    {
        if (panes.TryGetValue(id, out var existing) && ReferenceEquals(existing, view)) return;
        if (existing is not null) Children.Remove(existing);
        panes[id] = view;
        // Panes go under the dividers and the drop highlight.
        Children.Insert(0, view);
        InvalidateArrange();
    }

    public void RemovePane(Guid id)
    {
        if (!panes.Remove(id, out var view)) return;
        Children.Remove(view);
        InvalidateArrange();
    }

    public IEnumerable<Guid> PaneIds => panes.Keys;

    LayoutRect Area(Size size) => new(0, 0, size.Width, size.Height);

    protected override Size MeasureOverride(Size available)
    {
        var frames = Frames(available);
        foreach (var (id, view) in panes)
        {
            var frame = frames.GetValueOrDefault(id);
            view.Measure(new Size(Math.Max(0, frame.Width), Math.Max(0, frame.Height)));
        }
        foreach (var divider in dividers.Values) divider.Measure(available);
        dropHighlight.Measure(available);
        return new Size(double.IsInfinity(available.Width) ? 0 : available.Width, double.IsInfinity(available.Height) ? 0 : available.Height);
    }

    IReadOnlyDictionary<Guid, LayoutRect> Frames(Size size)
    {
        if (tab is null || double.IsInfinity(size.Width) || double.IsInfinity(size.Height)) return new Dictionary<Guid, LayoutRect>();
        var area = Area(size);
        if (tab.Zoomed is { } zoomed) return new Dictionary<Guid, LayoutRect> { [zoomed] = area };
        return tab.Layout.Frames(area, TerminalTabModel.PaneSpacing);
    }

    protected override Size ArrangeOverride(Size final)
    {
        if (tab is null) return final;
        tab.PaneArea = new LayoutSize(Math.Max(1, final.Width), Math.Max(1, final.Height));
        var frames = Frames(final);
        foreach (var (id, view) in panes)
        {
            // A pane out of sight (behind a zoomed one) keeps running, at no size.
            var frame = frames.TryGetValue(id, out var f) ? f : new LayoutRect(0, 0, 0, 0);
            view.Arrange(new Rect(frame.X, frame.Y, Math.Max(0, frame.Width), Math.Max(0, frame.Height)));
            view.Visibility = frames.ContainsKey(id) ? Visibility.Visible : Visibility.Collapsed;
        }
        ArrangeDividers(final);
        dropHighlight.Arrange(new Rect(dropFrame.X, dropFrame.Y, Math.Max(0, dropFrame.Width), Math.Max(0, dropFrame.Height)));
        return final;
    }

    void ArrangeDividers(Size final)
    {
        var current = tab is null || tab.Zoomed is not null
            ? []
            : tab.Layout.Dividers(Area(final), TerminalTabModel.PaneSpacing);
        var keys = current.Select(d => d.Key).ToHashSet();
        foreach (var gone in dividers.Keys.Where(k => !keys.Contains(k)).ToList())
        {
            Children.Remove(dividers[gone]);
            dividers.Remove(gone);
        }
        foreach (var divider in current)
        {
            if (!dividers.TryGetValue(divider.Key, out var handle))
            {
                handle = new DividerHandle(this);
                dividers[divider.Key] = handle;
                Children.Insert(Children.IndexOf(dropHighlight), handle);
            }
            handle.Divider = divider;
            handle.Arrange(new Rect(divider.Frame.X, divider.Frame.Y, divider.Frame.Width, divider.Frame.Height));
        }
    }

    // ---- Dividers ----

    internal void Drag(SplitDivider divider, double position)
    {
        if (tab is null) return;
        var proposed = divider.RatioAt(position, TerminalTabModel.PaneSpacing);
        var container = divider.Axis == SplitAxis.Horizontal ? divider.Container.Width : divider.Container.Height;
        var ratio = tab.Layout.ClampedRatio(proposed, divider.Path, container, TerminalTabModel.MinimumPane, TerminalTabModel.PaneSpacing);
        tab.SetRatio(ratio, divider.Path);
        InvalidateArrange();
    }

    internal void Equalize(SplitDivider divider)
    {
        tab?.Equalize(divider.Path);
        InvalidateArrange();
    }

    /// The gap between two panes. Dragging it moves the split; a double click evens it.
    sealed partial class DividerHandle : Grid
    {
        readonly PaneLayoutPanel owner;
        SplitDivider? divider;
        double start;

        public DividerHandle(PaneLayoutPanel owner)
        {
            this.owner = owner;
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY;
            ManipulationStarted += (_, _) =>
            {
                if (divider is null) return;
                start = divider.Axis == SplitAxis.Horizontal ? divider.Frame.MidX : divider.Frame.MidY;
            };
            ManipulationDelta += (_, e) =>
            {
                if (divider is null) return;
                var delta = divider.Axis == SplitAxis.Horizontal ? e.Cumulative.Translation.X : e.Cumulative.Translation.Y;
                owner.Drag(divider, start + delta);
            };
            DoubleTapped += (_, _) => { if (divider is not null) owner.Equalize(divider); };
            AutomationProperties.SetName(this, "Pane divider");
        }

        public SplitDivider? Divider
        {
            get => divider;
            set
            {
                divider = value;
                if (value is null) return;
                AutomationProperties.SetAutomationId(this, "paneDivider" + value.Key);
                ProtectedCursor = InputSystemCursor.Create(value.Axis == SplitAxis.Horizontal
                    ? InputSystemCursorShape.SizeWestEast : InputSystemCursorShape.SizeNorthSouth);
            }
        }
    }

    // ---- Drop zones ----

    LayoutRect dropFrame;

    /// Where a drag at `point` would land: the pane under it and the side, or null.
    public (Guid Pane, PaneDropTarget Target, LayoutRect Frame)? DropAt(Point point, bool allowsCenter)
    {
        if (tab is null) return null;
        foreach (var (id, frame) in Frames(new Size(ActualWidth, ActualHeight)))
        {
            if (PaneDropTarget.At(new LayoutPoint(point.X, point.Y), frame, allowsCenter) is { } target)
                return (id, target, frame);
        }
        return null;
    }

    /// Lights up the half (or the whole pane) a drop would take.
    public void ShowDrop(LayoutRect? frame, Brush? brush = null)
    {
        if (frame is not { } rect)
        {
            dropHighlight.Visibility = Visibility.Collapsed;
            return;
        }
        dropFrame = rect;
        dropHighlight.BorderBrush = brush;
        dropHighlight.Background = brush is SolidColorBrush solid
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(48, solid.Color.R, solid.Color.G, solid.Color.B))
            : null;
        dropHighlight.CornerRadius = new CornerRadius(8);
        dropHighlight.Visibility = Visibility.Visible;
        InvalidateArrange();
    }
}
