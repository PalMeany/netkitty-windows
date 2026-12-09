using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace NetKitty.App.Terminal;

/// The connecting screen's small animations: fades, short slides, the line between steps
/// filling, the active step's pulse. Quiet on purpose (no bounce, no ripples). With Windows'
/// "Animation effects" off, everything lands at once and nothing loops.
static class Motion
{
    static Windows.UI.ViewManagement.UISettings? settings;

    /// Windows' Settings › Accessibility › Visual effects › Animation effects, read each time
    /// so a change applies without a restart.
    public static bool Enabled
    {
        get
        {
            try { return (settings ??= new Windows.UI.ViewManagement.UISettings()).AnimationsEnabled; }
            catch (Exception) { return true; }
        }
    }

    /// One animation of a double property. Zero length when animations are off.
    public static DoubleAnimation To(DependencyObject target, string path, double to, double ms,
        double? from = null, double delay = 0, EasingMode ease = EasingMode.EaseOut)
    {
        var on = Enabled;
        var animation = new DoubleAnimation
        {
            To = to,
            Duration = TimeSpan.FromMilliseconds(on ? ms : 0),
            BeginTime = TimeSpan.FromMilliseconds(on ? delay : 0),
            EasingFunction = new CubicEase { EasingMode = ease },
        };
        if (from is { } start && on) animation.From = start;
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, path);
        return animation;
    }

    public static Storyboard Play(params Timeline[] timelines)
    {
        var board = new Storyboard();
        foreach (var timeline in timelines) board.Children.Add(timeline);
        board.Begin();
        return board;
    }

    static TranslateTransform Translate(UIElement element)
    {
        if (element.RenderTransform is TranslateTransform translate) return translate;
        translate = new TranslateTransform();
        element.RenderTransform = translate;
        return translate;
    }

    /// Fades an element in while it rises `rise` px into place.
    public static void Enter(UIElement element, double rise = 12, double ms = 300, double delay = 0)
    {
        if (!Enabled) return;
        var translate = Translate(element);
        Play(To(element, "Opacity", 1, ms, from: 0, delay: delay),
             To(translate, "Y", 0, ms + 80, from: rise, delay: delay));
    }

    /// A short sideways shake, for the step a connection failed at.
    public static void Shake(UIElement element)
    {
        if (!Enabled) return;
        var translate = Translate(element);
        var keys = new DoubleAnimationUsingKeyFrames();
        double[] xs = [0, -5, 5, -3, 3, 0];
        for (var i = 0; i < xs.Length; i++)
            keys.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(i * 60), Value = xs[i] });
        Storyboard.SetTarget(keys, translate);
        Storyboard.SetTargetProperty(keys, "X");
        Play(keys);
    }
}
