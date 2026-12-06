namespace NetKitty.Logic.Shell;

/// The title bar's reserved columns (the caption buttons at the right, anything system-drawn
/// at the left) in view pixels, from `AppWindow.TitleBar` insets in physical pixels.
public static class TitleBarInsets
{
    /// The column width, or null to leave the column as it is. A minimized or not yet shown
    /// window reports a zero scale or odd insets, and `GridLength` throws on a negative, NaN
    /// or infinite width: from a dispatcher callback that ended the app (0xC000027B).
    public static double? Column(double insetPixels, double scale)
    {
        if (!double.IsFinite(scale) || scale <= 0) return null;
        if (!double.IsFinite(insetPixels)) return null;
        return Math.Max(0, insetPixels / scale);
    }
}
