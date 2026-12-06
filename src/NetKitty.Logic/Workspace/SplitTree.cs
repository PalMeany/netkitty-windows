using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetKitty.Logic.Workspace;

/// Which way a split runs.
public enum SplitAxis
{
    /// Side by side: the divider is upright.
    Horizontal,
    /// One above the other: the divider lies flat.
    Vertical,
}

/// A side of a pane: where focus moves, and where a dropped pane lands.
public enum PaneDirection { Left, Right, Up, Down }

public static class PaneDirectionExtensions
{
    /// The split that puts something on this side.
    public static SplitAxis Axis(this PaneDirection direction) =>
        direction is PaneDirection.Left or PaneDirection.Right ? SplitAxis.Horizontal : SplitAxis.Vertical;

    /// Left and up come first in a split.
    public static bool IsLeading(this PaneDirection direction) =>
        direction is PaneDirection.Left or PaneDirection.Up;
}

/// One branch of a split, on the way from the root to a node.
public enum SplitSide { First, Second }

/// Shorthands that infer the leaf type, and what does not depend on it.
public static class SplitNode
{
    /// A divider can't go closer to an edge than this, whatever is asked.
    public const double MinRatio = 0.05;
    public const double MaxRatio = 0.95;

    public static double ClampRatio(double ratio) => Math.Min(Math.Max(ratio, MinRatio), MaxRatio);

    public static SplitNode<TLeaf> Leaf<TLeaf>(TLeaf leaf) => new SplitNode<TLeaf>.Leaf(leaf);

    public static SplitNode<TLeaf> Split<TLeaf>(SplitAxis axis, double ratio, SplitNode<TLeaf> first, SplitNode<TLeaf> second) =>
        new SplitNode<TLeaf>.Split(axis, ratio, first, second);
}

/// Panes in nested splits: each split holds two nodes, along an axis, the first taking
/// `Ratio` of the room. Live tabs keep pane IDs in it; saved workspaces keep hosts.
/// Immutable, with value equality. Paths run from the root: `[]` is the root itself.
/// Saved as `{"pane": …}` or `{"split": {"axis", "first", "ratio", "second"}}`.
[JsonConverter(typeof(SplitNodeJsonConverterFactory))]
public abstract record SplitNode<TLeaf>
{
    private protected SplitNode() { }

    public sealed record Leaf(TLeaf Value) : SplitNode<TLeaf>;

    public sealed record Split(SplitAxis Axis, double Ratio, SplitNode<TLeaf> First, SplitNode<TLeaf> Second) : SplitNode<TLeaf>;

    /// Left to right, top to bottom.
    public IReadOnlyList<TLeaf> Leaves
    {
        get
        {
            var leaves = new List<TLeaf>();
            Collect(leaves);
            return leaves;
        }
    }

    void Collect(List<TLeaf> into)
    {
        switch (this)
        {
            case Leaf leaf: into.Add(leaf.Value); break;
            case Split split: split.First.Collect(into); split.Second.Collect(into); break;
        }
    }

    public int Count => this switch
    {
        Split split => split.First.Count + split.Second.Count,
        _ => 1,
    };

    public bool IsLeaf => this is Leaf;

    /// The axes the splits run along, for the tab's glyph.
    public IReadOnlySet<SplitAxis> Axes
    {
        get
        {
            var axes = new HashSet<SplitAxis>();
            void Walk(SplitNode<TLeaf> node)
            {
                if (node is not Split split) return;
                axes.Add(split.Axis);
                Walk(split.First);
                Walk(split.Second);
            }
            Walk(this);
            return axes;
        }
    }

    public SplitNode<T> Map<T>(Func<TLeaf, T> transform) => this switch
    {
        Split split => new SplitNode<T>.Split(split.Axis, split.Ratio, split.First.Map(transform), split.Second.Map(transform)),
        Leaf leaf => new SplitNode<T>.Leaf(transform(leaf.Value)),
        _ => throw new InvalidOperationException(),
    };

    /// Keeps the leaves `keep` accepts. A split that loses one side becomes its other side,
    /// which takes the room; null when nothing is left. (Swift's `compactMap` without the
    /// transform; follow it with `Map`.)
    public SplitNode<TLeaf>? Keep(Func<TLeaf, bool> keep)
    {
        switch (this)
        {
            case Leaf leaf:
                return keep(leaf.Value) ? this : null;
            case Split split:
                var first = split.First.Keep(keep);
                var second = split.Second.Keep(keep);
                if (first is not null && second is not null)
                    return ReferenceEquals(first, split.First) && ReferenceEquals(second, split.Second)
                        ? this : new Split(split.Axis, split.Ratio, first, second);
                return first ?? second;
            default:
                throw new InvalidOperationException();
        }
    }

    /// Swift's `compactMap`: drops the leaves `transform` has nothing for, as `Keep` does,
    /// and turns the rest. For value-type results, use `Keep` then `Map`.
    public SplitNode<T>? CompactMap<T>(Func<TLeaf, T?> transform) where T : class
    {
        switch (this)
        {
            case Leaf leaf:
                return transform(leaf.Value) is { } value ? new SplitNode<T>.Leaf(value) : null;
            case Split split:
                var first = split.First.CompactMap(transform);
                var second = split.Second.CompactMap(transform);
                if (first is not null && second is not null) return new SplitNode<T>.Split(split.Axis, split.Ratio, first, second);
                return first ?? second;
            default:
                throw new InvalidOperationException();
        }
    }

    // Paths

    /// The node at the end of a path from the root; null if the path leads nowhere.
    public SplitNode<TLeaf>? NodeAt(IReadOnlyList<SplitSide> path)
    {
        var node = this;
        foreach (var step in path)
        {
            if (node is not Split split) return null;
            node = step == SplitSide.First ? split.First : split.Second;
        }
        return node;
    }

    /// This tree with the node at `path` replaced. A path that leads nowhere changes nothing.
    public SplitNode<TLeaf> Replacing(IReadOnlyList<SplitSide> path, SplitNode<TLeaf> node) => Replacing(path, 0, node);

    SplitNode<TLeaf> Replacing(IReadOnlyList<SplitSide> path, int index, SplitNode<TLeaf> node)
    {
        if (index == path.Count) return node;
        if (this is not Split split) return this;
        return path[index] == SplitSide.First
            ? split with { First = split.First.Replacing(path, index + 1, node) }
            : split with { Second = split.Second.Replacing(path, index + 1, node) };
    }

    /// The path to the first leaf that matches; null if none does.
    public IReadOnlyList<SplitSide>? PathWhere(Func<TLeaf, bool> matches)
    {
        var path = new List<SplitSide>();
        return Find(this) ? path : null;

        bool Find(SplitNode<TLeaf> node)
        {
            switch (node)
            {
                case Leaf leaf:
                    return matches(leaf.Value);
                case Split split:
                    path.Add(SplitSide.First);
                    if (Find(split.First)) return true;
                    path[^1] = SplitSide.Second;
                    if (Find(split.Second)) return true;
                    path.RemoveAt(path.Count - 1);
                    return false;
                default:
                    return false;
            }
        }
    }

    // Sizes

    /// How many panes sit in a row along an axis: what an equal share is counted in.
    public int Weight(SplitAxis axis)
    {
        if (this is not Split split) return 1;
        int a = split.First.Weight(axis), b = split.Second.Weight(axis);
        return split.Axis == axis ? a + b : Math.Max(a, b);
    }

    /// Every divider in this subtree placed so that the panes in a row are the same size.
    public SplitNode<TLeaf> Equalized()
    {
        if (this is not Split split) return this;
        double a = split.First.Weight(split.Axis), b = split.Second.Weight(split.Axis);
        return new Split(split.Axis, a / (a + b), split.First.Equalized(), split.Second.Equalized());
    }

    /// The smallest length this subtree fits in along an axis, with every pane at least
    /// `minimum` and `spacing` between neighbours.
    public double MinimumLength(SplitAxis axis, LayoutSize minimum, double spacing)
    {
        if (this is not Split split) return axis == SplitAxis.Horizontal ? minimum.Width : minimum.Height;
        var a = split.First.MinimumLength(axis, minimum, spacing);
        var b = split.Second.MinimumLength(axis, minimum, spacing);
        return split.Axis == axis ? a + b + spacing : Math.Max(a, b);
    }

    // Geometry

    /// Where each pane goes in a rectangle, with `spacing` between neighbours. In leaf order.
    public IReadOnlyList<(TLeaf Leaf, LayoutRect Frame)> Frames(LayoutRect rect, double spacing = 0)
    {
        var frames = new List<(TLeaf, LayoutRect)>();
        void Walk(SplitNode<TLeaf> node, LayoutRect area)
        {
            switch (node)
            {
                case Leaf leaf:
                    frames.Add((leaf.Value, area));
                    break;
                case Split split:
                    var (a, _, b) = Divide(area, split.Axis, split.Ratio, spacing);
                    Walk(split.First, a);
                    Walk(split.Second, b);
                    break;
            }
        }
        Walk(this, rect);
        return frames;
    }

    /// The dividers between panes, each with the path to its split; parents before children.
    public IReadOnlyList<SplitDivider> Dividers(LayoutRect rect, double spacing = 0)
    {
        var dividers = new List<SplitDivider>();
        void Walk(SplitNode<TLeaf> node, LayoutRect area, SplitSide[] path)
        {
            if (node is not Split split) return;
            var (a, gap, b) = Divide(area, split.Axis, split.Ratio, spacing);
            dividers.Add(new SplitDivider(path, split.Axis, gap, area));
            Walk(split.First, a, [.. path, SplitSide.First]);
            Walk(split.Second, b, [.. path, SplitSide.Second]);
        }
        Walk(this, rect, []);
        return dividers;
    }

    static (LayoutRect First, LayoutRect Gap, LayoutRect Second) Divide(LayoutRect rect, SplitAxis axis, double ratio, double spacing)
    {
        var length = axis == SplitAxis.Horizontal ? rect.Width : rect.Height;
        var room = Math.Max(0, length - spacing);
        var firstLength = room * ratio;
        return axis == SplitAxis.Horizontal
            ? (new LayoutRect(rect.MinX, rect.MinY, firstLength, rect.Height),
               new LayoutRect(rect.MinX + firstLength, rect.MinY, length - room, rect.Height),
               new LayoutRect(rect.MinX + firstLength + (length - room), rect.MinY, room - firstLength, rect.Height))
            : (new LayoutRect(rect.MinX, rect.MinY, rect.Width, firstLength),
               new LayoutRect(rect.MinX, rect.MinY + firstLength, rect.Width, length - room),
               new LayoutRect(rect.MinX, rect.MinY + firstLength + (length - room), rect.Width, room - firstLength));
    }
}

/// The gap between the two sides of a split, which drags to resize them.
public sealed record SplitDivider(IReadOnlyList<SplitSide> Path, SplitAxis Axis, LayoutRect Frame, LayoutRect Container)
{
    // Frame: the gap itself. Container: the whole split, both sides and the gap.

    /// The path as text ("", "1", "12"…), a stable key for the view's divider elements.
    public string Key => string.Concat(Path.Select(side => side == SplitSide.First ? '1' : '2'));

    /// The ratio that puts the divider's middle at `position`, measured along its axis in the
    /// same space as `Container`. Not clamped: pass it through PaneLayout.ClampedRatio.
    public double RatioAt(double position, double spacing)
    {
        var start = Axis == SplitAxis.Horizontal ? Container.MinX : Container.MinY;
        var length = Axis == SplitAxis.Horizontal ? Container.Width : Container.Height;
        var room = length - spacing;
        if (!(room > 0)) return 0.5;
        return (position - start - spacing / 2) / room;
    }

    public bool Equals(SplitDivider? other) =>
        other is not null && Path.SequenceEqual(other.Path) && Axis == other.Axis && Frame == other.Frame && Container == other.Container;

    public override int GetHashCode() => HashCode.Combine(Key, Axis, Frame, Container);
}

sealed class SplitNodeJsonConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(SplitNode<>);

    public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(SplitNodeJsonConverter<>).MakeGenericType(type.GetGenericArguments()))!;
}

/// The Mac's format. Decoding clamps ratios into range and rejects an unknown axis, a
/// ratio that is not a number, and anything that is neither a pane nor a split.
sealed class SplitNodeJsonConverter<TLeaf> : JsonConverter<SplitNode<TLeaf>>
{
    public override SplitNode<TLeaf> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        return Decode(document.RootElement, options);
    }

    static SplitNode<TLeaf> Decode(JsonElement element, JsonSerializerOptions options)
    {
        if (element.ValueKind != JsonValueKind.Object) throw new JsonException("A split node is an object.");
        if (element.TryGetProperty("pane", out var pane) && pane.ValueKind != JsonValueKind.Null)
        {
            var leaf = pane.Deserialize<TLeaf>(options);
            if (leaf is null) throw new JsonException("A pane is empty.");
            return new SplitNode<TLeaf>.Leaf(leaf);
        }
        if (!element.TryGetProperty("split", out var split) || split.ValueKind != JsonValueKind.Object)
            throw new JsonException("A split node is a pane or a split.");
        if (!split.TryGetProperty("ratio", out var ratioElement) || ratioElement.ValueKind != JsonValueKind.Number
            || !ratioElement.TryGetDouble(out var ratio) || !double.IsFinite(ratio))
            throw new JsonException("A split's ratio is not a number.");
        var axis = split.TryGetProperty("axis", out var axisElement) && axisElement.ValueKind == JsonValueKind.String
            ? axisElement.GetString() switch
            {
                "horizontal" => SplitAxis.Horizontal,
                "vertical" => SplitAxis.Vertical,
                _ => throw new JsonException("Unknown split axis."),
            }
            : throw new JsonException("A split has no axis.");
        if (!split.TryGetProperty("first", out var first) || !split.TryGetProperty("second", out var second))
            throw new JsonException("A split has two sides.");
        return new SplitNode<TLeaf>.Split(axis, SplitNode.ClampRatio(ratio), Decode(first, options), Decode(second, options));
    }

    public override void Write(Utf8JsonWriter writer, SplitNode<TLeaf> value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        switch (value)
        {
            case SplitNode<TLeaf>.Leaf leaf:
                writer.WritePropertyName("pane");
                JsonSerializer.Serialize(writer, leaf.Value, options);
                break;
            case SplitNode<TLeaf>.Split split:
                writer.WriteStartObject("split");
                writer.WriteString("axis", split.Axis == SplitAxis.Horizontal ? "horizontal" : "vertical");
                writer.WritePropertyName("first");
                Write(writer, split.First, options);
                writer.WriteNumber("ratio", split.Ratio);
                writer.WritePropertyName("second");
                Write(writer, split.Second, options);
                writer.WriteEndObject();
                break;
        }
        writer.WriteEndObject();
    }
}
