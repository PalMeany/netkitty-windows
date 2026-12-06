using System.Text.Json;
using NetKitty.Logic.Workspace;
using Xunit;
using static NetKitty.Logic.Workspace.SplitNode;

namespace NetKitty.Tests.Workspace;

public class SplitTreeTests
{
    [Fact]
    public void CompactMapGivesTheRoomToTheSibling()
    {
        var tree = Split(SplitAxis.Horizontal, 0.3, Leaf("a"), Split(SplitAxis.Vertical, 0.6, Leaf("b"), Leaf("c")));
        Assert.Equal(Split(SplitAxis.Horizontal, 0.3, Leaf("a"), Leaf("c")), tree.CompactMap(s => s == "b" ? null : s));
        Assert.Equal(Leaf("a"), tree.CompactMap(s => s == "a" ? s : null));
        Assert.Null(tree.CompactMap<string>(_ => null));
        Assert.Equal(["A", "B", "C"], tree.Map(s => s.ToUpperInvariant()).Leaves);
    }

    [Fact]
    public void KeepIsCompactMapWithoutTheTransform()
    {
        var tree = Split(SplitAxis.Horizontal, 0.3, Leaf(1), Split(SplitAxis.Vertical, 0.6, Leaf(2), Leaf(3)));
        Assert.Equal(Split(SplitAxis.Horizontal, 0.3, Leaf(1), Leaf(3)), tree.Keep(n => n != 2));
        Assert.Equal(Leaf(2), tree.Keep(n => n == 2));
        Assert.Null(tree.Keep(_ => false));
        Assert.Same(tree, tree.Keep(_ => true));
    }

    [Fact]
    public void JsonRoundTripAndPlainFormat()
    {
        var tree = Split(SplitAxis.Vertical, 0.25, Leaf("a"), Leaf("b"));
        var json = JsonSerializer.Serialize(tree);
        Assert.Equal(tree, JsonSerializer.Deserialize<SplitNode<string>>(json));
        Assert.Contains("\"axis\":\"vertical\"", json);
        Assert.Contains("\"pane\":\"a\"", json);
        Assert.Equal("""{"split":{"axis":"vertical","first":{"pane":"a"},"ratio":0.25,"second":{"pane":"b"}}}""", json);
    }

    [Fact]
    public void GuidLeavesRoundTrip()
    {
        var tree = Split(SplitAxis.Horizontal, 0.5, Leaf(Guid.NewGuid()), Split(SplitAxis.Vertical, 0.7, Leaf(Guid.NewGuid()), Leaf(Guid.NewGuid())));
        Assert.Equal(tree, JsonSerializer.Deserialize<SplitNode<Guid>>(JsonSerializer.Serialize(tree)));
    }

    [Fact]
    public void DecodingClampsRatiosAndRejectsJunk()
    {
        const string wild = """{"split":{"axis":"horizontal","ratio":7,"first":{"pane":"a"},"second":{"pane":"b"}}}""";
        Assert.Equal(Split(SplitAxis.Horizontal, 0.95, Leaf("a"), Leaf("b")), JsonSerializer.Deserialize<SplitNode<string>>(wild));
        const string low = """{"split":{"axis":"vertical","ratio":-1,"first":{"pane":"a"},"second":{"pane":"b"}}}""";
        Assert.Equal(Split(SplitAxis.Vertical, 0.05, Leaf("a"), Leaf("b")), JsonSerializer.Deserialize<SplitNode<string>>(low));
        foreach (var junk in new[]
        {
            """{"split":{"axis":"diagonal","ratio":0.5,"first":{"pane":"a"},"second":{"pane":"b"}}}""",
            """{"split":{"axis":"vertical","ratio":"half","first":{"pane":"a"},"second":{"pane":"b"}}}""",
            """{"split":{"axis":"vertical","ratio":1e400,"first":{"pane":"a"},"second":{"pane":"b"}}}""",
            """{"split":{"axis":"vertical","ratio":0.5,"first":{"pane":"a"}}}""",
            """{"pane":null}""",
            "{}",
            "[]",
        })
            Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize<SplitNode<string>>(junk));
    }

    [Fact]
    public void WeightCountsPanesInARow()
    {
        var tree = Split(SplitAxis.Horizontal, 0.5, Split(SplitAxis.Vertical, 0.5, Leaf(1), Leaf(2)),
            Split(SplitAxis.Horizontal, 0.5, Leaf(3), Leaf(4)));
        Assert.Equal(3, tree.Weight(SplitAxis.Horizontal));
        Assert.Equal(2, tree.Weight(SplitAxis.Vertical));
        Assert.Equal(4, tree.Count);
        Assert.Equal(new HashSet<SplitAxis> { SplitAxis.Horizontal, SplitAxis.Vertical }, tree.Axes);
        Assert.Empty(Leaf(1).Axes);
        Assert.True(Leaf(1).IsLeaf);
        Assert.False(tree.IsLeaf);
    }

    [Fact]
    public void PathsReachNodes()
    {
        var tree = Split(SplitAxis.Horizontal, 0.5, Leaf(1), Split(SplitAxis.Vertical, 0.5, Leaf(2), Leaf(3)));
        Assert.Equal([SplitSide.Second, SplitSide.Second], tree.PathWhere(n => n == 3));
        Assert.Equal([SplitSide.First], tree.PathWhere(n => n == 1));
        Assert.Null(tree.PathWhere(n => n == 9));
        Assert.Empty(Leaf(1).PathWhere(n => n == 1)!);
        Assert.Equal(Leaf(2), tree.NodeAt([SplitSide.Second, SplitSide.First]));
        Assert.Same(tree, tree.NodeAt([]));
        Assert.Null(tree.NodeAt([SplitSide.First, SplitSide.First]));
        Assert.Equal(tree, tree.Replacing([SplitSide.First, SplitSide.Second], Leaf(9))); // a path to nowhere changes nothing
        Assert.Equal(
            Split(SplitAxis.Horizontal, 0.5, Leaf(1), Split(SplitAxis.Vertical, 0.5, Leaf(2), Leaf(9))),
            tree.Replacing([SplitSide.Second, SplitSide.Second], Leaf(9)));
        Assert.Equal(Leaf(9), tree.Replacing([], Leaf(9)));
    }

    [Fact]
    public void EqualizedCountsPanesInARow()
    {
        // 1 | (2 | (3 / 4)): three columns.
        var tree = Split(SplitAxis.Horizontal, 0.9, Leaf(1),
            Split(SplitAxis.Horizontal, 0.1, Leaf(2), Split(SplitAxis.Vertical, 0.2, Leaf(3), Leaf(4))));
        Assert.Equal(
            Split(SplitAxis.Horizontal, 1.0 / 3, Leaf(1),
                Split(SplitAxis.Horizontal, 0.5, Leaf(2), Split(SplitAxis.Vertical, 0.5, Leaf(3), Leaf(4)))),
            tree.Equalized());
        Assert.Equal(Leaf(1), Leaf(1).Equalized());
    }

    [Fact]
    public void FramesAndDividersWithSpacing()
    {
        var tree = Split(SplitAxis.Vertical, 0.5, Leaf("top"), Leaf("bottom"));
        var frames = tree.Frames(new LayoutRect(0, 10, 100, 108), spacing: 8);
        Assert.Equal([("top", new LayoutRect(0, 10, 100, 50)), ("bottom", new LayoutRect(0, 68, 100, 50))], frames);
        var divider = Assert.Single(tree.Dividers(new LayoutRect(0, 10, 100, 108), spacing: 8));
        Assert.Equal(new LayoutRect(0, 60, 100, 8), divider.Frame);
        Assert.Equal(new LayoutRect(0, 10, 100, 108), divider.Container);
        Assert.Equal("", divider.Key);
        Assert.Equal(0.5, divider.RatioAt(64, 8), 9);
        Assert.Equal(0.5, new SplitDivider([], SplitAxis.Vertical, default, new LayoutRect(0, 0, 100, 4)).RatioAt(30, 8));
    }

    [Fact]
    public void SpacingLargerThanTheRoomLeavesEmptyPanes()
    {
        var frames = Split(SplitAxis.Horizontal, 0.5, Leaf(1), Leaf(2)).Frames(new LayoutRect(0, 0, 4, 10), spacing: 8);
        Assert.Equal(new LayoutRect(0, 0, 0, 10), frames[0].Frame);
        Assert.Equal(new LayoutRect(4, 0, 0, 10), frames[1].Frame);
    }

    [Fact]
    public void DividersCompareByTheirPath()
    {
        var a = new SplitDivider([SplitSide.First, SplitSide.Second], SplitAxis.Vertical, default, default);
        var b = new SplitDivider(new List<SplitSide> { SplitSide.First, SplitSide.Second }, SplitAxis.Vertical, default, default);
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.Equal("12", a.Key);
    }

    [Fact]
    public void DirectionsKnowTheirAxisAndOrder()
    {
        Assert.Equal(SplitAxis.Horizontal, PaneDirection.Left.Axis());
        Assert.Equal(SplitAxis.Horizontal, PaneDirection.Right.Axis());
        Assert.Equal(SplitAxis.Vertical, PaneDirection.Up.Axis());
        Assert.Equal(SplitAxis.Vertical, PaneDirection.Down.Axis());
        Assert.True(PaneDirection.Left.IsLeading());
        Assert.True(PaneDirection.Up.IsLeading());
        Assert.False(PaneDirection.Right.IsLeading());
        Assert.False(PaneDirection.Down.IsLeading());
    }
}
