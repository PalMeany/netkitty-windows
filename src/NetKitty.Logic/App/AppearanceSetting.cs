using CommunityToolkit.Mvvm.ComponentModel;

namespace NetKitty.Logic.App;

public enum AppearanceMode { System, Light, Dark }

/// The app's light or dark look: following the system by default, as the owner chose. The
/// app applies it to every window as `RequestedTheme`.
public sealed partial class AppearanceSetting : ObservableObject
{
    public static IReadOnlyList<(AppearanceMode Mode, string Title)> Choices { get; } =
        [(AppearanceMode.System, "System"), (AppearanceMode.Light, "Light"), (AppearanceMode.Dark, "Dark")];

    readonly IPreferenceStore preferences;
    [ObservableProperty] private AppearanceMode mode;

    public AppearanceSetting(IPreferenceStore preferences)
    {
        this.preferences = preferences;
        // "auto" is what the Mac writes; the same word here keeps the two files alike.
        mode = preferences.GetString(PreferenceKeys.Appearance) switch
        {
            "dark" => AppearanceMode.Dark,
            "light" => AppearanceMode.Light,
            _ => AppearanceMode.System,
        };
    }

    partial void OnModeChanged(AppearanceMode value)
    {
        OnPropertyChanged(nameof(ForcesDark));
        preferences.Set(PreferenceKeys.Appearance, value switch
        {
            AppearanceMode.Dark => "dark",
            AppearanceMode.Light => "light",
            _ => "auto",
        });
    }

    /// Null follows the system; otherwise dark or not.
    public bool? ForcesDark => Mode switch
    {
        AppearanceMode.Dark => true,
        AppearanceMode.Light => false,
        _ => null,
    };
}
