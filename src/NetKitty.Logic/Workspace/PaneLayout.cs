namespace NetKitty.Logic.Workspace;

/// What the tab's glyph shows.
public enum PaneShape { Single, Columns, Rows, Grid }

/// The panes of one session tab: a tree of splits, one pane focused, and whether keys typed
/// in the focused one go to all of them. A Swift value type on the Mac: here a class with
/// value equality and `Clone()`. Not thread-safe; use it on the UI thread.
public sealed class PaneLayout : IEquatable<PaneLayout>
{
    /// Three by three. More would leave each terminal too small to use.
    public const int MaxPanes = 9;

    public SplitNode<Guid> Root { get; private set; }
    public Guid Focused { get; private set; }

    bool broadcast;
    /// Keys typed in the focused pane go to every pane. Always off while there is one pane.
    public bool Broadcast
    {
        get => broadcast;
        set => broadcast = value && IsSplit;
    }

    /// One pane blown up to the whole tab (Maximize); the others keep running behind it.
    public Guid? Zoomed { get; private set; }

    public PaneLayout(Guid first)
    {
        Root = SplitNode.Leaf(first);
        Focused = first;
    }

    PaneLayout(SplitNode<Guid> root, Guid focused, bool broadcast, Guid? zoomed)
    {
        Root = root;
        Focused = focused;
        this.broadcast = broadcast;
        Zoomed = zoomed;
    }

    /// A saved or moved tree. Null if a pane is in it twice or it is too big. An unknown
    /// `focused` falls back to the first pane.
    public static PaneLayout? FromTree(SplitNode<Guid> root, Guid? focused = null)
    {
        var panes = root.Leaves;
        if (panes.Distinct().Count() != panes.Count || panes.Count > MaxPanes || panes.Count == 0) return null;
        var focus = focused is { } id && panes.Contains(id) ? id : panes[0];
        return new PaneLayout(root, focus, false, null);
    }

    public PaneLayout Clone() => new(Root, Focused, broadcast, Zoomed);

    /// Left to right, top to bottom.
    public IReadOnlyList<Guid> Panes => Root.Leaves;
    public bool IsSplit => !Root.IsLeaf;
    public bool CanSplit => Root.Count < MaxPanes;

    public PaneShape Shape
    {
        get
        {
            var axes = Root.Axes;
            if (axes.Count == 0) return PaneShape.Single;
            if (axes.Count == 2) return PaneShape.Grid;
            return axes.Contains(SplitAxis.Horizontal) ? PaneShape.Columns : PaneShape.Rows;
        }
    }

    // Adding and removing

    /// Splits the focused pane: the new one goes to its right, or below it, and is focused.
    public bool Split(Guid adding, SplitAxis axis) =>
        Insert(SplitNode.Leaf(adding), Focused, axis == SplitAxis.Horizontal ? PaneDirection.Right : PaneDirection.Down);

    /// Puts panes on one side of a pane, which gives up half its room. The new focused pane
    /// is `focus`, or the first of the new panes. Ends Maximize.
    public bool Insert(SplitNode<Guid> added, Guid beside, PaneDirection side, Guid? focus = null)
    {
        var @new = added.Leaves;
        var path = PathTo(beside);
        if (path is null || Root.Count + @new.Count > MaxPanes || @new.Intersect(Panes).Any() || @new.Distinct().Count() != @new.Count)
            return false;
        var pane = SplitNode.Leaf(beside);
        var split = side.IsLeading()
            ? SplitNode.Split(side.Axis(), 0.5, added, pane)
            : SplitNode.Split(side.Axis(), 0.5, pane, added);
        Root = Root.Replacing(path, split);
        Focused = focus is { } id && @new.Contains(id) ? id : @new[0];
        Zoomed = null;
        return true;
    }

    /// Removes a pane, and its neighbour in the split takes the room. Returns false for the
    /// last one, which closes the tab instead, and for a pane that is not here.
    public bool Remove(Guid id)
    {
        if (!IsSplit || PathTo(id) is not { Count: > 0 } path) return false;
        var side = path[^1];
        var parent = path.Take(path.Count - 1).ToList();
        var sibling = Root.NodeAt([.. parent, side == SplitSide.First ? SplitSide.Second : SplitSide.First]);
        if (sibling is null) return false;
        Root = Root.Replacing(parent, sibling);
        if (Focused == id)
        {
            // The pane that was next to it, in the part that grew.
            var leaves = sibling.Leaves;
            Focused = side == SplitSide.First ? leaves[0] : leaves[^1];
        }
        if (Zoomed == id || !IsSplit) Zoomed = null;
        if (!IsSplit) broadcast = false;
        return true;
    }

    /// Moves a pane of this tab next to another one. Broadcast stays as it was.
    public bool Move(Guid id, Guid beside, PaneDirection side)
    {
        if (id == beside || !Panes.Contains(id) || !Panes.Contains(beside)) return false;
        var moved = Clone();
        if (!moved.Remove(id) || !moved.Insert(SplitNode.Leaf(id), beside, side)) return false;
        moved.Broadcast = broadcast;
        (Root, Focused, broadcast, Zoomed) = (moved.Root, moved.Focused, moved.broadcast, moved.Zoomed);
        return true;
    }

    /// Two panes trade places; the sizes stay where they are, and focus follows its pane.
    public bool Swap(Guid a, Guid b)
    {
        if (a == b || !Panes.Contains(a) || !Panes.Contains(b)) return false;
        Root = Root.Map(id => id == a ? b : id == b ? a : id);
        return true;
    }

    // Sizes

    /// Moves a divider. The ratio stays inside SplitNode.MinRatio…MaxRatio; a path to a pane,
    /// or nowhere, and a ratio that is not a number change nothing.
    public void SetRatio(double ratio, IReadOnlyList<SplitSide> path)
    {
        if (Root.NodeAt(path) is not SplitNode<Guid>.Split split || !double.IsFinite(ratio)) return;
        Root = Root.Replacing(path, split with { Ratio = SplitNode.ClampRatio(ratio) });
    }

    /// Double-clicking a divider: the panes on both sides of it, and in every split inside
    /// them, get the same share. No path: the whole tab.
    public void Equalize(IReadOnlyList<SplitSide>? path = null)
    {
        path ??= [];
        if (Root.NodeAt(path) is not { } node) return;
        Root = Root.Replacing(path, node.Equalized());
    }

    /// The ratio a divider can take when dragged towards `proposed`, keeping every pane at
    /// least `minimum`. `container` is the split's own length along its axis.
    public double ClampedRatio(double proposed, IReadOnlyList<SplitSide> path, double container, LayoutSize minimum, double spacing)
    {
        if (Root.NodeAt(path) is not SplitNode<Guid>.Split split) return proposed;
        var room = container - spacing;
        if (!(room > 0) || !double.IsFinite(proposed)) return split.Ratio;
        var low = split.First.MinimumLength(split.Axis, minimum, spacing) / room;
        var high = 1 - split.Second.MinimumLength(split.Axis, minimum, spacing) / room;
        // Too small for both minimums: keep the divider where it is.
        if (!(low <= high)) return split.Ratio;
        return Math.Min(Math.Max(proposed, Math.Max(low, SplitNode.MinRatio)), Math.Min(high, SplitNode.MaxRatio));
    }

    /// Where each pane goes. The view shows only `Zoomed` (over the whole area) while set.
    public IReadOnlyDictionary<Guid, LayoutRect> Frames(LayoutRect rect, double spacing = 0) =>
        Root.Frames(rect, spacing).ToDictionary(frame => frame.Leaf, frame => frame.Frame);

    public IReadOnlyList<SplitDivider> Dividers(LayoutRect rect, double spacing = 0) => Root.Dividers(rect, spacing);

    // Focus

    /// An unknown pane is ignored. While zoomed, the newly focused pane is the one shown.
    public void Focus(Guid id)
    {
        if (!Panes.Contains(id)) return;
        Focused = id;
        if (Zoomed is not null) Zoomed = id;
    }

    /// Maximize, or back to the split. Only a split tab has anything to zoom.
    public void ToggleZoom(Guid id)
    {
        if (!IsSplit || !Panes.Contains(id)) return;
        Zoomed = Zoomed == id ? null : id;
        Focused = id;
    }

    /// Ctrl+Alt and an arrow (⌥⌘ on the Mac): the pane next to the focused one on that side,
    /// as they are drawn. Pass the size the panes were last drawn in.
    public void Focus(PaneDirection direction, LayoutSize? size = null)
    {
        if (Neighbour(Focused, direction, size) is { } next) Focus(next);
    }

    /// The pane that touches `id` on a side: the nearest one there that shares some of its
    /// edge, and of those the one that shares the most, then the top or left one.
    public Guid? Neighbour(Guid id, PaneDirection direction, LayoutSize? size = null)
    {
        var area = size ?? LayoutSize.Unit;
        var frames = Root.Frames(new LayoutRect(0, 0, area.Width, area.Height));
        LayoutRect? found = null;
        foreach (var (leaf, frame) in frames)
            if (leaf == id) { found = frame; break; }
        if (found is not { } source) return null;
        var epsilon = Math.Max(area.Width, area.Height) * 1e-6;
        (Guid Id, double Distance, double Overlap, double Start)? best = null;
        foreach (var (other, frame) in frames)
        {
            if (other == id) continue;
            var distance = direction switch
            {
                PaneDirection.Left => source.MinX - frame.MaxX,
                PaneDirection.Right => frame.MinX - source.MaxX,
                PaneDirection.Up => source.MinY - frame.MaxY,
                _ => frame.MinY - source.MaxY,
            };
            double overlap, start;
            if (direction.Axis() == SplitAxis.Horizontal)
            {
                overlap = Math.Min(source.MaxY, frame.MaxY) - Math.Max(source.MinY, frame.MinY);
                start = frame.MinY;
            }
            else
            {
                overlap = Math.Min(source.MaxX, frame.MaxX) - Math.Max(source.MinX, frame.MinX);
                start = frame.MinX;
            }
            if (!(distance >= -epsilon) || !(overlap > epsilon)) continue;
            if (best is { } current)
            {
                if (distance > current.Distance + epsilon) continue;
                if (Math.Abs(distance - current.Distance) <= epsilon)
                {
                    if (overlap < current.Overlap - epsilon) continue;
                    if (Math.Abs(overlap - current.Overlap) <= epsilon && start >= current.Start) continue;
                }
            }
            best = (other, distance, overlap, start);
        }
        return best?.Id;
    }

    /// In reading order, wrapping around.
    public void FocusNext() => Step(1);
    public void FocusPrevious() => Step(-1);

    void Step(int delta)
    {
        var panes = Panes;
        var index = IndexOf(panes, Focused);
        if (index < 0) return;
        Focus(panes[(index + delta + panes.Count) % panes.Count]);
    }

    /// Where keys typed in `source` go. A pane that is not focused only answers for itself,
    /// such as a terminal's reply to a status query.
    public IReadOnlyList<Guid> TargetsForInputFrom(Guid source) =>
        broadcast && source == Focused ? Panes : [source];

    IReadOnlyList<SplitSide>? PathTo(Guid id) => Root.PathWhere(leaf => leaf == id);

    static int IndexOf(IReadOnlyList<Guid> list, Guid id)
    {
        for (var i = 0; i < list.Count; i++) if (list[i] == id) return i;
        return -1;
    }

    public bool Equals(PaneLayout? other) =>
        other is not null && Root == other.Root && Focused == other.Focused && broadcast == other.broadcast && Zoomed == other.Zoomed;

    public override bool Equals(object? obj) => Equals(obj as PaneLayout);

    /// Over mutable state: don't keep a PaneLayout in a hash set while changing it.
    public override int GetHashCode() => HashCode.Combine(Root, Focused, broadcast, Zoomed);
}

/// Where something dragged over a pane would go: a new split on one side of it (`Edge`),
/// or in its place, the two trading places (`IsCenter`).
public readonly record struct PaneDropTarget
{
    /// The side; null for the center.
    public PaneDirection? Edge { get; }
    public bool IsCenter => Edge is null;

    PaneDropTarget(PaneDirection? edge) => Edge = edge;

    public static PaneDropTarget Center => default;
    public static PaneDropTarget OnEdge(PaneDirection side) => new(side);

    /// The side whose edge the point is nearest, or the middle when `allowsCenter` and the
    /// point is in the inner third of both directions. Null outside the frame.
    public static PaneDropTarget? At(LayoutPoint point, LayoutRect frame, bool allowsCenter)
    {
        if (!(frame.Width > 0) || !(frame.Height > 0) || !frame.Contains(point)) return null;
        var x = (point.X - frame.MinX) / frame.Width;
        var y = (point.Y - frame.MinY) / frame.Height;
        if (allowsCenter && x >= 1.0 / 3 && x <= 2.0 / 3 && y >= 1.0 / 3 && y <= 2.0 / 3) return Center;
        // The first of equal distances wins: left, right, up, down.
        (PaneDirection Side, double Distance)[] distances =
            [(PaneDirection.Left, x), (PaneDirection.Right, 1 - x), (PaneDirection.Up, y), (PaneDirection.Down, 1 - y)];
        var nearest = distances[0];
        foreach (var candidate in distances) if (candidate.Distance < nearest.Distance) nearest = candidate;
        return OnEdge(nearest.Side);
    }

    /// The part of the pane to light up: the half the new pane would take, or all of it.
    public LayoutRect Highlight(LayoutRect frame) => Edge switch
    {
        PaneDirection.Left => new LayoutRect(frame.MinX, frame.MinY, frame.Width / 2, frame.Height),
        PaneDirection.Right => new LayoutRect(frame.MidX, frame.MinY, frame.Width / 2, frame.Height),
        PaneDirection.Up => new LayoutRect(frame.MinX, frame.MinY, frame.Width, frame.Height / 2),
        PaneDirection.Down => new LayoutRect(frame.MinX, frame.MidY, frame.Width, frame.Height / 2),
        _ => frame,
    };

    public override string ToString() => Edge is { } side ? $"Edge({side})" : "Center";
}

public enum PaneDragKind { Tab, Pane }

/// What a drag inside the window carries: a session tab from the strip, or a pane by its
/// header. Sent as text, so that it rides the system's drag and drop.
public readonly record struct PaneDragPayload(PaneDragKind Kind, Guid Id)
{
    public const string TabPrefix = "netkitty-tab:";
    public const string PanePrefix = "netkitty-pane:";

    public static PaneDragPayload Tab(Guid id) => new(PaneDragKind.Tab, id);
    public static PaneDragPayload Pane(Guid id) => new(PaneDragKind.Pane, id);

    /// `netkitty-tab:<UUID>` or `netkitty-pane:<UUID>`, the UUID in upper case as on the Mac.
    public string Text => (Kind == PaneDragKind.Tab ? TabPrefix : PanePrefix) + Id.ToString("D").ToUpperInvariant();

    /// Null for any other text. Whitespace around it is ignored; the UUID must be the
    /// hyphenated 36-character form, in either case.
    public static PaneDragPayload? FromText(string? text)
    {
        if (text is null) return null;
        text = text.Trim();
        if (text.StartsWith(TabPrefix, StringComparison.Ordinal)
            && Guid.TryParseExact(text.AsSpan(TabPrefix.Length), "D", out var tab))
            return Tab(tab);
        if (text.StartsWith(PanePrefix, StringComparison.Ordinal)
            && Guid.TryParseExact(text.AsSpan(PanePrefix.Length), "D", out var pane))
            return Pane(pane);
        return null;
    }

    /// A pane can trade places with another one; a whole tab only goes beside one.
    public bool AllowsCenter => Kind == PaneDragKind.Pane;
}
