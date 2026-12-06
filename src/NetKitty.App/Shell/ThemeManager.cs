using Microsoft.UI.Xaml;
using NetKitty.Logic.App;

namespace NetKitty.App.Shell;

/// Applies Settings → Appearance (System, Light, Dark) to every window, as `RequestedTheme`
/// on its root, and reads token colours for the few places that need a `Color` (caption
/// buttons).
public static class ThemeManager
{
    static readonly List<WeakReference<Window>> windows = new();
    static AppearanceSetting? setting;

    public static void Attach(AppearanceSetting appearance)
    {
        setting = appearance;
        appearance.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppearanceSetting.Mode)) ApplyAll();
        };
    }

    public static ElementTheme Theme => setting?.ForcesDark switch
    {
        true => ElementTheme.Dark,
        false => ElementTheme.Light,
        _ => ElementTheme.Default,
    };

    /// Keeps a window on the chosen theme from now on.
    public static void Track(Window window)
    {
        windows.Add(new WeakReference<Window>(window));
        window.Closed += (_, _) => windows.RemoveAll(w => !w.TryGetTarget(out var t) || t == window);
        Apply(window);
    }

    static void ApplyAll()
    {
        ThemeBrushes.Refresh();
        foreach (var reference in windows.ToList())
            if (reference.TryGetTarget(out var window)) Apply(window);
    }

    static void Apply(Window window)
    {
        if (window.Content is FrameworkElement root) root.RequestedTheme = Theme;
    }

    /// A colour token (`NkTextPrimary`) in the theme `element` shows.
    public static Windows.UI.Color Color(FrameworkElement element, string key)
    {
        var theme = element.ActualTheme == ElementTheme.Light ? "Light" : "Dark";
        return Find(Application.Current.Resources, theme, key) is Windows.UI.Color color
            ? color
            : Microsoft.UI.Colors.Gray;
    }

    internal static object? Find(ResourceDictionary dictionary, string theme, string key)
    {
        if (dictionary.ThemeDictionaries.TryGetValue(theme, out var themed)
            && themed is ResourceDictionary themeDictionary
            && themeDictionary.TryGetValue(key, out var value))
            return value;
        foreach (var merged in dictionary.MergedDictionaries)
            if (Find(merged, theme, key) is { } found) return found;
        return null;
    }
}
