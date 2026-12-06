namespace NetKitty.Logic.Workspace;

// Small geometry types for pane layout, in device-independent pixels, as CoreGraphics' on
// the Mac. Named apart from Windows.Foundation's Point/Size/Rect so that views can use both.

public readonly record struct LayoutPoint(double X, double Y);

public readonly record struct LayoutSize(double Width, double Height)
{
    /// What the arrows measure in when no real size is known.
    public static LayoutSize Unit => new(1, 1);
}

/// A rectangle; y grows downwards, as in WinUI (and SwiftUI).
public readonly record struct LayoutRect(double X, double Y, double Width, double Height)
{
    public LayoutRect(LayoutPoint origin, LayoutSize size) : this(origin.X, origin.Y, size.Width, size.Height) { }

    public double MinX => Math.Min(X, X + Width);
    public double MaxX => Math.Max(X, X + Width);
    public double MidX => (MinX + MaxX) / 2;
    public double MinY => Math.Min(Y, Y + Height);
    public double MaxY => Math.Max(Y, Y + Height);
    public double MidY => (MinY + MaxY) / 2;

    /// As CGRect.contains: the left and top edges are in, the right and bottom ones are not.
    public bool Contains(LayoutPoint point) =>
        point.X >= MinX && point.X < MaxX && point.Y >= MinY && point.Y < MaxY;
}
