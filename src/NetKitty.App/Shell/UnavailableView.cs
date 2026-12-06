using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NetKitty.Logic.App;

namespace NetKitty.App.Shell;

/// The core could not start. Nothing else can work, so say why.
public sealed class UnavailableView : Grid
{
    public UnavailableView(AppModel model)
    {
        AutomationProperties.SetAutomationId(this, "unavailable");
        var panel = new StackPanel
        {
            Spacing = 12, MaxWidth = 520, Padding = new Thickness(40),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        panel.Children.Add(new FontIcon
        {
            Glyph = "", FontSize = 36, HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["NkAccentWarningBrush"],
        });
        panel.Children.Add(new TextBlock
        {
            Text = "NetKitty can’t start", HorizontalAlignment = HorizontalAlignment.Center,
            Style = (Style)Application.Current.Resources["NkTitleTextStyle"],
        });
        panel.Children.Add(new TextBlock
        {
            Text = model.UnavailableReason ?? "", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            IsTextSelectionEnabled = true, Style = (Style)Application.Current.Resources["NkCaptionTextStyle"],
        });
        Children.Add(panel);
    }
}
