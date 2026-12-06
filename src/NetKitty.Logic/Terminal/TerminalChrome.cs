namespace NetKitty.Logic.Terminal;

/// The colours around a terminal, from its theme, as `ChromePalette` on the Mac: pane
/// headers, the side panel and the bars take them, so a light theme lights the whole tab.
/// The shell may derive the tab bar the same way. Every value is 0xRRGGBB.
public sealed record TerminalChrome(
    bool IsDark, uint Terminal, uint Background, uint Surface, uint Selected, uint Text, uint SecondaryText,
    uint Accent, uint OnAccent, uint Warning)
{
    public const double MinimumTextContrast = 4.5;

    public static TerminalChrome Derive(TerminalTheme theme)
    {
        var background = Mix(theme.Background, theme.Foreground, 0.01);
        var surface = Mix(theme.Background, theme.Foreground, 0.08);
        var selected = Mix(theme.Background, theme.Foreground, 0.16);
        // The UI's own text colours from the tokens, when a theme's foreground reads badly.
        var fallback = theme.IsDark ? 0xFFFFFFu : 0x1B1D2Au;
        var text = Contrast(theme.Foreground, background) >= MinimumTextContrast ? theme.Foreground : fallback;
        var secondary = Mix(text, background, 0.38);
        var onAccent = Contrast(0xFFFFFF, theme.Accent) >= Contrast(0x111111, theme.Accent) ? 0xFFFFFFu : 0x111111u;
        // Broadcast's yellow, as on the Mac, from the theme's own palette.
        var warning = theme.Ansi.Length > 11 ? theme.Ansi[11] : 0xE5A93Du;
        return new TerminalChrome(theme.IsDark, theme.Background, background, surface, selected, text, secondary,
            theme.Accent, onAccent, warning);
    }

    static (double R, double G, double B) Components(uint c) =>
        (((c >> 16) & 0xFF) / 255.0, ((c >> 8) & 0xFF) / 255.0, (c & 0xFF) / 255.0);

    static uint Make(double r, double g, double b)
    {
        static uint Byte(double v) => (uint)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return Byte(r) << 16 | Byte(g) << 8 | Byte(b);
    }

    /// Moves `color` toward `target` by `amount`, from 0 (none) to 1 (all the way).
    public static uint Mix(uint color, uint target, double amount)
    {
        var (r1, g1, b1) = Components(color);
        var (r2, g2, b2) = Components(target);
        return Make(r1 + (r2 - r1) * amount, g1 + (g2 - g1) * amount, b1 + (b2 - b1) * amount);
    }

    /// WCAG relative luminance.
    public static double Luminance(uint color)
    {
        static double Linear(double c) => c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        var (r, g, b) = Components(color);
        return 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);
    }

    /// WCAG contrast ratio, from 1 to 21.
    public static double Contrast(uint a, uint b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }
}
