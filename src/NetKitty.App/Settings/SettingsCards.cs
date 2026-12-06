using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NetKitty.App.Shell;
using NetKitty.Logic.Settings;

namespace NetKitty.App.Settings;

/// The cards and rows of a settings page, as SettingsCard and SettingsRow on the Mac. Other
/// areas use these for their pages too.
public static class SettingsCards
{
    /// A card with a title, its rows, and a footnote.
    public static Border Card(string? title, string? footer, params UIElement[] content)
    {
        var stack = new StackPanel { Spacing = 12 };
        if (title is not null) stack.Children.Add(new TextBlock { Text = title, Style = Form.Style("NkTitleTextStyle") });
        foreach (var item in content) stack.Children.Add(item);
        if (footer is not null) stack.Children.Add(Form.Note(footer));
        var card = new Border
        {
            Background = Form.Brush("NkBgSurfaceBrush"),
            CornerRadius = (CornerRadius)Application.Current.Resources["NkCornerXl"],
            Padding = new Thickness(20),
            Child = stack,
        };
        if (title is not null) AutomationProperties.SetName(card, title);
        return card;
    }

    /// A label at the left, its control at the right.
    public static Grid Row(string title, string? detail, UIElement? control)
    {
        var grid = new Grid { ColumnSpacing = 12, MinHeight = 30 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var labels = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(new TextBlock { Text = title, Style = Form.Style("NkBodyStrongTextStyle"), TextWrapping = TextWrapping.Wrap });
        if (detail is not null) labels.Children.Add(Form.Note(detail));
        grid.Children.Add(labels);
        if (control is FrameworkElement element)
        {
            element.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(element, 1);
            grid.Children.Add(element);
        }
        return grid;
    }

    public static ToggleSwitch Switch(bool value, Action<bool> set, string name, string id)
    {
        var toggle = new ToggleSwitch { IsOn = value, OnContent = "", OffContent = "", MinWidth = 0 };
        toggle.Toggled += (_, _) => set(toggle.IsOn);
        AutomationProperties.SetName(toggle, name);
        AutomationProperties.SetAutomationId(toggle, id);
        return toggle;
    }

    public static StackPanel Page(params UIElement[] cards)
    {
        var stack = new StackPanel { Spacing = 16 };
        foreach (var card in cards) stack.Children.Add(card);
        return stack;
    }

    /// A page another area will fill.
    public static UIElement Placeholder(SettingsPage page) => Page(Card(SettingsPages.Title(page), null,
        Form.Text(page switch
        {
            SettingsPage.Terminal => "Font, theme, cursor, scrollback and session logs. These settings come with the terminal, and change live from a terminal’s side panel (Ctrl+.).",
            SettingsPage.AI => "Your own AI endpoint and key. Nothing is sent until you ask.",
            _ => "Not here yet.",
        })));
}
