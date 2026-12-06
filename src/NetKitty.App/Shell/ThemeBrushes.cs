using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace NetKitty.App.Shell;

/// Token brushes for views built in code, that follow Settings → Appearance live.
///
/// `Application.Current.Resources["NkBgSelectedBrush"]` resolves against the application's
/// theme, which is the system's at launch, not the Light or Dark the user picked (that is set
/// as `RequestedTheme` on each window's root). With the system dark and NetKitty light, the
/// settings cards and the title-bar tabs stayed dark. Here each key gets one shared
/// `SolidColorBrush`, recoloured in place when the theme changes, so everything painted with
/// it changes too.
public static class ThemeBrushes
{
    static readonly Dictionary<string, SolidColorBrush> cache = new();

    public static Brush Get(string key)
    {
        if (cache.TryGetValue(key, out var shared)) return shared;
        if (Resolve(key) is not SolidColorBrush source) return (Brush)Application.Current.Resources[key];
        shared = new SolidColorBrush(source.Color) { Opacity = source.Opacity };
        cache[key] = shared;
        return shared;
    }

    /// The theme in effect: the user's choice, or the application's (the system's) for System.
    static string ThemeKey => ThemeManager.Theme switch
    {
        ElementTheme.Light => "Light",
        ElementTheme.Dark => "Dark",
        _ => Application.Current.RequestedTheme == ApplicationTheme.Light ? "Light" : "Dark",
    };

    static object? Resolve(string key) =>
        ThemeManager.Find(Application.Current.Resources, ThemeKey, key) ?? Application.Current.Resources[key];

    /// Recolours every brush handed out for the theme now in effect.
    public static void Refresh()
    {
        foreach (var (key, brush) in cache)
            if (Resolve(key) is SolidColorBrush source)
            {
                brush.Color = source.Color;
                brush.Opacity = source.Opacity;
            }
    }
}
