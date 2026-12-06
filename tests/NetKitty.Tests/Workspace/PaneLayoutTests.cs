using NetKitty.Logic.Workspace;
using Xunit;
using static NetKitty.Logic.Workspace.SplitNode;

namespace NetKitty.Tests.Workspace;

public class PaneLayoutTests
{
    readonly Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid(), d = Guid.NewGuid(), e = Guid.NewGuid();

    const SplitAxis H = SplitAxis.Horizontal, V = SplitAxis.Vertical;

    /// a | b on top, c | d below: split right, then each one down.
    PaneLayout Grid()
    {
        var layout = new PaneLayout(a);
        layout.Split(b, H);
        layout.Focus(a);
        layout.Split(c, V);
        layout.Focus(b);
        layout.Split(d, V);
        return layout;
    }

    [Fact]
    public void StartsWithOnePaneAndNoBroadcast()
    {
        var layout = new PaneLayout(a);
        Assert.False(layout.IsSplit);
        Assert.Equal(PaneShape.Single, layout.Shape);
        layout.Broadcast = true;
        Assert.False(layout.Broadcast); // one pane has nobody to broadcast to
        Assert.Equal([a], layout.TargetsForInputFrom(a));
        Assert.Null(layout.Zoomed);
    }

    [Fact]
    public void SplitTheFocusedPaneRightOrDown()
    {
        var layout = new PaneLayout(a);
        Assert.True(layout.Split(b, V));
        Assert.Equal(Split(V, 0.5, Leaf(a), Leaf(b)), layout.Root);
        Assert.Equal(b, layout.Focused);
        Assert.Equal(PaneShape.Rows, layout.Shape);
        layout.Focus(a);
        layout.Split(c, H);
        // Only the focused pane is split; the other keeps its room.
        Assert.Equal(Split(V, 0.5, Split(H, 0.5, Leaf(a), Leaf(c)), Leaf(b)), layout.Root);
        Assert.Equal([a, c, b], layout.Panes);
        Assert.Equal(c, layout.Focused);
        Assert.Equal(PaneShape.Grid, layout.Shape);
        Assert.False(layout.Split(c, V)); // no pane twice
    }

    [Fact]
    public void ColumnsShape()
    {
        var layout = new PaneLayout(a);
        layout.Split(b, H);
        Assert.Equal(PaneShape.Columns, layout.Shape);
    }

    [Fact]
    public void AGridIsTwoByTwo()
    {
        var layout = Grid();
        Assert.Equal([a, c, b, d], layout.Panes);
        var frames = layout.Frames(new LayoutRect(0, 0, 200, 100));
        Assert.Equal(new LayoutRect(0, 0, 100, 50), frames[a]);
        Assert.Equal(new LayoutRect(0, 50, 100, 50), frames[c]);
        Assert.Equal(new LayoutRect(100, 0, 100, 50), frames[b]);
        Assert.Equal(new LayoutRect(100, 50, 100, 50), frames[d]);
    }

    [Fact]
    public void FramesLeaveSpacingBetweenPanes()
    {
        var layout = new PaneLayout(a);
        layout.Split(b, H);
        var frames = layout.Frames(new LayoutRect(10, 0, 208, 100), spacing: 8);
        Assert.Equal(new LayoutRect(10, 0, 100, 100), frames[a]);
        Assert.Equal(new LayoutRect(118, 0, 100, 100), frames[b]);
        var dividers = layout.Dividers(new LayoutRect(10, 0, 208, 100), spacing: 8);
        Assert.Single(dividers);
        Assert.Equal(new LayoutRect(110, 0, 8, 100), dividers[0].Frame);
        Assert.Empty(dividers[0].Path);
        Assert.Equal(0.5, dividers[0].RatioAt(114, 8), 9);
        Assert.Equal(0.25, dividers[0].RatioAt(64, 8), 9);
    }

    [Fact]
    public void DividersCarryThePathToTheirSplit()
    {
        var dividers = Grid().Dividers(new LayoutRect(0, 0, 200, 100));
        Assert.Equal<IEnumerable<SplitSide>[]>([[], [SplitSide.First], [SplitSide.Second]], dividers.Select(x => x.Path).ToArray());
        Assert.Equal([H, V, V], dividers.Select(x => x.Axis));
        Assert.Equal(new LayoutRect(100, 0, 100, 100), dividers[2].Container);
    }

    [Fact]
    public void StopsAtNinePanes()
    {
        var layout = new PaneLayout(a);
        for (var i = 1; i < PaneLayout.MaxPanes; i++) Assert.True(layout.Split(Guid.NewGuid(), H));
        Assert.False(layout.CanSplit);
        Assert.False(layout.Split(e, V));
        Assert.Equal(PaneLayout.MaxPanes, layout.Panes.Count);
    }

    [Fact]
    public void ClosingAPaneGivesItsRoomToTheOtherSide()
    {
        var layout = Grid();
        layout.SetRatio(0.7, []);
        layout.Focus(c);
        Assert.True(layout.Remove(c));
        Assert.Equal(Split(H, 0.7, Leaf(a), Split(V, 0.5, Leaf(b), Leaf(d))), layout.Root);
        Assert.Equal(a, layout.Focused); // the pane that grew takes focus
        layout.Focus(b);
        Assert.True(layout.Remove(a));
        Assert.Equal(Split(V, 0.5, Leaf(b), Leaf(d)), layout.Root);
        Assert.Equal(b, layout.Focused); // closing a pane that is not focused keeps focus
    }

    [Fact]
    public void ClosingTheFirstSideFocusesTheNearestPaneOfTheSecond()
    {
        var layout = new PaneLayout(a);
        layout.Split(b, H);
        layout.Split(c, H);
        layout.Focus(a);
        layout.Remove(a);
        Assert.Equal(b, layout.Focused); // b was next to a, c is further away
    }

    [Fact]
    public void RemovingEndsBroadcastAtOnePane()
    {
        var layout = new PaneLayout(a);
        layout.Split(b, H);
        layout.Split(c, H);
        layout.Broadcast = true;
        Assert.True(layout.Remove(c));
        Assert.Equal(b, layout.Focused);
        Assert.True(layout.Broadcast);
        Assert.True(layout.Remove(a));
        Assert.False(layout.Broadcast);
        Assert.False(layout.Remove(b)); // the last pane closes the tab instead
        Assert.False(layout.Remove(e)); // an unknown pane is ignored
    }

    [Fact]
    public void FocusCyclesInReadingOrder()
    {
        var layout = Grid();
        layout.Focus(a);
        layout.FocusNext();
        Assert.Equal(c, layout.Focused);
        layout.FocusNext();
        layout.FocusNext();
        layout.FocusNext();
        Assert.Equal(a, layout.Focused); // wraps around
        layout.FocusPrevious();
        Assert.Equal(d, layout.Focused);
        layout.Focus(e);
        Assert.Equal(d, layout.Focused); // an unknown pane is ignored
    }

    [Fact]
    public void BroadcastSendsOnlyWhatTheFocusedPaneTypes()
    {
        var layout = new PaneLayout(a);
        layout.Split(b, H);
        layout.Broadcast = true;
        Assert.Equal([a, b], layout.TargetsForInputFrom(b));
        // A pane that is not focused only answers for itself, such as a terminal's reply
        // to a status query.
        Assert.Equal([a], layout.TargetsForInputFrom(a));
    }

    [Fact]
    public void MaximizeShowsOnePaneUntilToggledOrSplit()
    {
        var layout = new PaneLayout(a);
        layout.ToggleZoom(a);
        Assert.Null(layout.Zoomed); // one pane has nothing to zoom
        layout.Split(b, H);
        layout.ToggleZoom(a);
        Assert.Equal(a, layout.Zoomed);
        Assert.Equal(a, layout.Focused);
        layout.Focus(b);
        Assert.Equal(b, layout.Zoomed); // moving focus while zoomed shows that pane
        layout.ToggleZoom(b);
        Assert.Null(layout.Zoomed);
        layout.ToggleZoom(b);
        layout.Split(c, V);
        Assert.Null(layout.Zoomed); // a new pane brings the split back
        layout.ToggleZoom(c);
        layout.Remove(c);
        Assert.Null(layout.Zoomed);
    }

    // Moving focus by geometry

    [Fact]
    public void ArrowsInARow()
    {
        var layout = new PaneLayout(a);
        layout.Split(b, H);
        layout.Split(c, H);
        layout.Focus(PaneDirection.Left);
        Assert.Equal(b, layout.Focused);
        layout.Focus(PaneDirection.Left);
        layout.Focus(PaneDirection.Left);
        Assert.Equal(a, layout.Focused); // the edge stops it
        layout.Focus(PaneDirection.Down);
        Assert.Equal(a, layout.Focused); // side by side, up and down do nothing
        layout.Focus(PaneDirection.Right);
        Assert.Equal(b, layout.Focused);
    }

    [Fact]
    public void ArrowsInAGrid()
    {
        var layout = Grid();
        layout.Focus(a);
        layout.Focus(PaneDirection.Down);
        Assert.Equal(c, layout.Focused);
        layout.Focus(PaneDirection.Right);
        Assert.Equal(d, layout.Focused);
        layout.Focus(PaneDirection.Up);
        Assert.Equal(b, layout.Focused);
        layout.Focus(PaneDirection.Left);
        Assert.Equal(a, layout.Focused);
        layout.Focus(PaneDirection.Up);
        Assert.Equal(a, layout.Focused);
    }

    [Fact]
    public void ArrowsAcrossPanesOfDifferentSizes()
    {
        // a on the left the whole height; b above c on the right.
        var layout = new PaneLayout(a);
        layout.Split(b, H);
        layout.Split(c, V);
        Assert.Equal(b, layout.Neighbour(a, PaneDirection.Right)); // a tie goes to the top one
        Assert.Equal(a, layout.Neighbour(c, PaneDirection.Left));
        Assert.Equal(a, layout.Neighbour(b, PaneDirection.Left));
        Assert.Null(layout.Neighbour(a, PaneDirection.Down));
        Assert.Null(layout.Neighbour(e, PaneDirection.Down));
        // Move the right column's divider up: c now shares more of a's edge.
        layout.SetRatio(0.3, [SplitSide.Second]);
        Assert.Equal(c, layout.Neighbour(a, PaneDirection.Right)); // the one that shares more of the edge
    }

    [Fact]
    public void ArrowsSkipPanesThatDoNotShareTheEdge()
    {
        // Top row a | b; below it c the full width, then d | e at the bottom.
        var root = Split(V, 0.33, Split(H, 0.5, Leaf(a), Leaf(b)), Split(V, 0.5, Leaf(c), Split(H, 0.8, Leaf(d), Leaf(e))));
        var layout = PaneLayout.FromTree(root, e)!;
        layout.Focus(PaneDirection.Up);
        Assert.Equal(c, layout.Focused); // the pane right above, not the top row
        layout.Focus(PaneDirection.Up);
        Assert.Equal(a, layout.Focused);
        layout.Focus(b);
        layout.Focus(PaneDirection.Down);
        Assert.Equal(c, layout.Focused);
        layout.Focus(PaneDirection.Down);
        Assert.Equal(d, layout.Focused); // the leftmost of the two below
        Assert.Equal(e, layout.Neighbour(d, PaneDirection.Right));
    }

    [Fact]
    public void ArrowsUseTheRealSizeWhenGiven()
    {
        var layout = new PaneLayout(a);
        layout.Split(b, H);
        layout.Focus(PaneDirection.Left, new LayoutSize(1600, 900));
        Assert.Equal(a, layout.Focused);
    }

    // Ratios

    [Fact]
    public void DraggingADividerKeepsEveryPaneAboveTheMinimum()
    {
        var layout = Grid();
        var minimum = new LayoutSize(100, 60);
        // 400 wide with 8 between: each side needs 100.
        Assert.Equal(0.25, layout.ClampedRatio(0.1, [], 408, minimum, 8), 9);
        Assert.Equal(0.75, layout.ClampedRatio(0.9, [], 408, minimum, 8), 9);
        Assert.Equal(0.6, layout.ClampedRatio(0.6, [], 408, minimum, 8), 9);
        Assert.Equal(0.5, layout.ClampedRatio(0.2, [], 150, minimum, 8)); // too small for both: the divider stays
        Assert.Equal(0.5, layout.ClampedRatio(double.NaN, [], 408, minimum, 8));
        Assert.Equal(0.42, layout.ClampedRatio(0.42, [SplitSide.First, SplitSide.First], 408, minimum, 8)); // not a divider
    }

    [Fact]
    public void ClampedRatioNeverPassesTheRange()
    {
        var layout = new PaneLayout(a);
        layout.Split(b, H);
        var tiny = new LayoutSize(1, 1);
        Assert.Equal(0.05, layout.ClampedRatio(0, [], 1000, tiny, 0), 9);
        Assert.Equal(0.95, layout.ClampedRatio(1, [], 1000, tiny, 0), 9);
    }

    [Fact]
    public void TheMinimumCountsEveryPaneInARow()
    {
        var layout = new PaneLayout(a);
        layout.Split(b, H);
        layout.Split(c, H);
        // a | (b | c): the right side needs two panes and a gap.
        var ratio = layout.ClampedRatio(0.9, [], 1008, new LayoutSize(100, 50), 8);
        Assert.Equal(1 - 208.0 / 1000, ratio, 9);
        Assert.Equal(50, layout.Root.MinimumLength(V, new LayoutSize(100, 50), 8));
    }

    [Fact]
    public void SetRatioStaysInRange()
    {
        var layout = new PaneLayout(a);
        layout.Split(b, H);
        layout.SetRatio(2, []);
        Assert.Equal(Split(H, 0.95, Leaf(a), Leaf(b)), layout.Root);
        layout.SetRatio(double.NaN, []);
        Assert.Equal(Split(H, 0.95, Leaf(a), Leaf(b)), layout.Root);
        layout.SetRatio(0.3, [SplitSide.First]);
        Assert.Equal(Split(H, 0.95, Leaf(a), Leaf(b)), layout.Root); // a pane has no divider
    }

    [Fact]
    public void EqualizeGivesEveryPaneInARowTheSameShare()
    {
        var layout = new PaneLayout(a);
        layout.Split(b, H);
        layout.Split(c, H);
        layout.Split(d, V);
        // a | (b | (c / d)): three columns.
        layout.Equalize();
        var frames = layout.Frames(new LayoutRect(0, 0, 300, 100));
        Assert.Equal(100, frames[a].Width, 9);
        Assert.Equal(100, frames[b].Width, 9);
        Assert.Equal(100, frames[c].Width, 9);
        Assert.Equal(50, frames[d].Height, 9);
    }

    [Fact]
    public void EqualizeOnlyTouchesTheSplitUnderTheDivider()
    {
        var layout = Grid();
        layout.SetRatio(0.8, []);
        layout.SetRatio(0.2, [SplitSide.First]);
        layout.SetRatio(0.3, [SplitSide.Second]);
        layout.Equalize([SplitSide.First]);
        Assert.Equal(Split(H, 0.8, Split(V, 0.5, Leaf(a), Leaf(c)), Split(V, 0.3, Leaf(b), Leaf(d))), layout.Root);
    }

    // Moving panes

    [Fact]
    public void InsertPutsPanesOnTheChosenSide()
    {
        foreach (var (side, expected) in new[]
        {
            (PaneDirection.Left, Split(H, 0.5, Leaf(b), Leaf(a))),
            (PaneDirection.Right, Split(H, 0.5, Leaf(a), Leaf(b))),
            (PaneDirection.Up, Split(V, 0.5, Leaf(b), Leaf(a))),
            (PaneDirection.Down, Split(V, 0.5, Leaf(a), Leaf(b))),
        })
        {
            var layout = new PaneLayout(a);
            Assert.True(layout.Insert(Leaf(b), a, side));
            Assert.Equal(expected, layout.Root);
            Assert.Equal(b, layout.Focused);
        }
    }

    [Fact]
    public void InsertingASplitTabKeepsItsLayout()
    {
        var layout = new PaneLayout(a);
        layout.Split(b, H);
        var other = Split(V, 0.3, Leaf(c), Leaf(d));
        Assert.True(layout.Insert(other, b, PaneDirection.Down, focus: d));
        Assert.Equal(Split(H, 0.5, Leaf(a), Split(V, 0.5, Leaf(b), other)), layout.Root);
        Assert.Equal(d, layout.Focused);
        Assert.False(layout.Insert(Leaf(c), a, PaneDirection.Left)); // a pane that is already here
        Assert.False(layout.Insert(Leaf(e), Guid.NewGuid(), PaneDirection.Left)); // next to nothing
        Assert.False(layout.Insert(Split(H, 0.5, Leaf(e), Leaf(e)), a, PaneDirection.Left)); // a pane twice
    }

    [Fact]
    public void InsertWithAnUnknownFocusFocusesTheFirstNewPane()
    {
        var layout = new PaneLayout(a);
        Assert.True(layout.Insert(Split(H, 0.5, Leaf(b), Leaf(c)), a, PaneDirection.Right, focus: e));
        Assert.Equal(b, layout.Focused);
    }

    [Fact]
    public void InsertRefusesWhatWouldGoPastTheLimit()
    {
        var layout = new PaneLayout(a);
        for (var i = 2; i < PaneLayout.MaxPanes; i++) layout.Split(Guid.NewGuid(), H);
        Assert.False(layout.Insert(Split(V, 0.5, Leaf(b), Leaf(c)), a, PaneDirection.Up));
        Assert.True(layout.Insert(Leaf(b), a, PaneDirection.Up));
    }

    [Fact]
    public void MoveAPaneWithinTheTab()
    {
        var layout = new PaneLayout(a);
        layout.Split(b, H);
        layout.Split(c, H);
        layout.Broadcast = true;
        Assert.True(layout.Move(a, c, PaneDirection.Down));
        Assert.Equal(Split(H, 0.5, Leaf(b), Split(V, 0.5, Leaf(c), Leaf(a))), layout.Root);
        Assert.Equal(a, layout.Focused);
        Assert.True(layout.Broadcast);
        Assert.False(layout.Move(a, a, PaneDirection.Left));
        Assert.False(layout.Move(a, e, PaneDirection.Left));
    }

    [Fact]
    public void MovingOneOfTwoPanesKeepsBroadcast()
    {
        var layout = new PaneLayout(a);
        layout.Split(b, H);
        layout.Broadcast = true;
        Assert.True(layout.Move(b, a, PaneDirection.Up));
        Assert.Equal(Split(V, 0.5, Leaf(b), Leaf(a)), layout.Root);
        Assert.True(layout.Broadcast);
    }

    [Fact]
    public void SwapKeepsTheSizes()
    {
        var layout = Grid();
        layout.SetRatio(0.7, []);
        layout.Focus(a);
        Assert.True(layout.Swap(a, d));
        Assert.Equal(Split(H, 0.7, Split(V, 0.5, Leaf(d), Leaf(c)), Split(V, 0.5, Leaf(b), Leaf(a))), layout.Root);
        Assert.Equal(a, layout.Focused); // focus follows the pane, wherever it went
        Assert.False(layout.Swap(a, e));
        Assert.False(layout.Swap(a, a));
    }

    [Fact]
    public void ARestoredTreeIsChecked()
    {
        Assert.Null(PaneLayout.FromTree(Split(H, 0.5, Leaf(a), Leaf(a)))); // a pane twice
        var layout = PaneLayout.FromTree(Split(H, 0.5, Leaf(a), Leaf(b)), focused: e);
        Assert.Equal(a, layout?.Focused); // an unknown focus falls back to the first pane
        Assert.Equal(b, PaneLayout.FromTree(Split(H, 0.5, Leaf(a), Leaf(b)), focused: b)?.Focused);
        var ten = Enumerable.Range(0, 10).Select(_ => Leaf(Guid.NewGuid())).Aggregate((x, y) => Split(H, 0.5, x, y));
        Assert.Null(PaneLayout.FromTree(ten)); // too big
    }

    [Fact]
    public void CloneIsIndependentAndEqual()
    {
        var layout = Grid();
        layout.Broadcast = true;
        var copy = layout.Clone();
        Assert.Equal(layout, copy);
        copy.Remove(a);
        Assert.NotEqual(layout, copy);
        Assert.Equal(4, layout.Panes.Count);
    }

    // Drop zones

    [Fact]
    public void DropZonesAreTheNearestEdge()
    {
        var frame = new LayoutRect(100, 0, 400, 200);
        Assert.Equal(PaneDropTarget.OnEdge(PaneDirection.Left), PaneDropTarget.At(new LayoutPoint(110, 100), frame, false));
        Assert.Equal(PaneDropTarget.OnEdge(PaneDirection.Right), PaneDropTarget.At(new LayoutPoint(490, 100), frame, false));
        Assert.Equal(PaneDropTarget.OnEdge(PaneDirection.Up), PaneDropTarget.At(new LayoutPoint(300, 10), frame, false));
        Assert.Equal(PaneDropTarget.OnEdge(PaneDirection.Down), PaneDropTarget.At(new LayoutPoint(300, 190), frame, false));
        // The middle still goes somewhere.
        Assert.Equal(PaneDropTarget.OnEdge(PaneDirection.Left), PaneDropTarget.At(new LayoutPoint(300, 100), frame, false));
        Assert.Null(PaneDropTarget.At(new LayoutPoint(50, 100), frame, false)); // outside the pane
        Assert.Null(PaneDropTarget.At(new LayoutPoint(500, 100), frame, false)); // the right edge is outside
        Assert.Null(PaneDropTarget.At(new LayoutPoint(0, 0), new LayoutRect(0, 0, 0, 10), false));
    }

    [Fact]
    public void TheMiddleSwapsWhenAllowed()
    {
        var frame = new LayoutRect(0, 0, 300, 300);
        Assert.Equal(PaneDropTarget.Center, PaneDropTarget.At(new LayoutPoint(150, 150), frame, true));
        Assert.True(PaneDropTarget.At(new LayoutPoint(150, 150), frame, true)!.Value.IsCenter);
        Assert.Equal(PaneDropTarget.OnEdge(PaneDirection.Up), PaneDropTarget.At(new LayoutPoint(150, 20), frame, true));
    }

    [Fact]
    public void DropHighlightIsTheHalfTheNewPaneTakes()
    {
        var frame = new LayoutRect(0, 0, 400, 200);
        Assert.Equal(new LayoutRect(200, 0, 200, 200), PaneDropTarget.OnEdge(PaneDirection.Right).Highlight(frame));
        Assert.Equal(new LayoutRect(0, 0, 200, 200), PaneDropTarget.OnEdge(PaneDirection.Left).Highlight(frame));
        Assert.Equal(new LayoutRect(0, 0, 400, 100), PaneDropTarget.OnEdge(PaneDirection.Up).Highlight(frame));
        Assert.Equal(new LayoutRect(0, 100, 400, 100), PaneDropTarget.OnEdge(PaneDirection.Down).Highlight(frame));
        Assert.Equal(frame, PaneDropTarget.Center.Highlight(frame));
    }
}

public class PaneDragPayloadTests
{
    [Fact]
    public void RoundTripsAsText()
    {
        var id = Guid.NewGuid();
        foreach (var payload in new[] { PaneDragPayload.Tab(id), PaneDragPayload.Pane(id) })
            Assert.Equal(payload, PaneDragPayload.FromText(payload.Text));
        Assert.Equal(PaneDragPayload.Tab(id), PaneDragPayload.FromText($" {PaneDragPayload.Tab(id).Text}\n"));
        Assert.Equal(PaneDragPayload.Pane(id), PaneDragPayload.FromText("netkitty-pane:" + id.ToString("D")));
        Assert.Equal("netkitty-tab:" + id.ToString("D").ToUpperInvariant(), PaneDragPayload.Tab(id).Text);
        Assert.True(PaneDragPayload.Pane(id).AllowsCenter);
        Assert.False(PaneDragPayload.Tab(id).AllowsCenter);
    }

    [Fact]
    public void OtherTextIsNotAPayload()
    {
        foreach (var text in new[]
        {
            "", "hello", Guid.NewGuid().ToString(), "netkitty-tab:", "netkitty-pane:not-a-uuid",
            $"netkitty-window:{Guid.NewGuid()}", $"netkitty-tab:{Guid.NewGuid():N}", $"netkitty-tab:{{{Guid.NewGuid()}}}",
        })
            Assert.Null(PaneDragPayload.FromText(text));
        Assert.Null(PaneDragPayload.FromText(null));
    }
}
