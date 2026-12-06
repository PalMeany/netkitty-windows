using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NetKitty.App.Shell;
using NetKitty.Logic.Shell;

namespace NetKitty.App.Settings;

/// Every key of the app, from the same table the window's keys come from. Read-only, as on
/// the Mac: keys can't be changed.
public sealed class ShortcutsSettingsPage : UserControl
{
    public ShortcutsSettingsPage()
    {
        var note = new TextBlock
        {
            Text = "In a terminal, Ctrl+letter keys go to the shell. The app's Ctrl+letter shortcuts work there with Shift added: Ctrl+Shift+T, Ctrl+Shift+W, Ctrl+Shift+K.",
            TextWrapping = TextWrapping.Wrap, Style = Form.Style("NkBodyTextStyle"), Foreground = Form.Brush("NkTextSecondaryBrush"),
        };
        AutomationProperties.SetAutomationId(note, "shortcutsTerminalNote");
        var cards = new List<UIElement> { note };
        foreach (var (group, shortcuts) in Shortcuts.Groups)
        {
            var rows = new List<UIElement> { Line(new TextBlock { Text = "Shortcut", Style = Form.Style("NkCaptionTextStyle"), Foreground = Form.Brush("NkTextTertiaryBrush") }, "Action", header: true) };
            foreach (var shortcut in shortcuts)
            {
                var row = Line(Keys(shortcut), shortcut.Title);
                AutomationProperties.SetAutomationId(row, "shortcut-" + shortcut.Action);
                AutomationProperties.SetName(row, $"{shortcut.Title}: {shortcut.KeysText}");
                rows.Add(row);
            }
            cards.Add(SettingsCards.Card(Shortcuts.GroupTitle(group), null, rows.ToArray()));
        }
        Content = SettingsCards.Page(cards.ToArray());
    }

    static Grid Line(FrameworkElement keys, string action, bool header = false)
    {
        var grid = new Grid { ColumnSpacing = 12, MinHeight = header ? 0 : 30 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        keys.VerticalAlignment = VerticalAlignment.Center;
        var text = new TextBlock
        {
            Text = action, VerticalAlignment = VerticalAlignment.Center,
            Style = Form.Style(header ? "NkCaptionTextStyle" : "NkBodyTextStyle"),
        };
        if (header) text.Foreground = Form.Brush("NkTextTertiaryBrush");
        Grid.SetColumn(text, 1);
        grid.Children.Add(keys);
        grid.Children.Add(text);
        return grid;
    }

    /// Separate keycaps, as Termius draws them; a family reads "Ctrl + 1…9".
    static FrameworkElement Keys(Shortcut shortcut)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        if (shortcut.Combos.Count == 0)
        {
            panel.Children.Add(new TextBlock { Text = "None", Style = Form.Style("NkBodyTextStyle"), Foreground = Form.Brush("NkTextTertiaryBrush") });
            return panel;
        }
        var first = shortcut.Combos[0];
        var caps = first.Caps.ToList();
        if (shortcut.FamilyKey is { } family)
        {
            foreach (var cap in caps.Take(caps.Count - 1)) panel.Children.Add(Cap(cap));
            panel.Children.Add(new TextBlock { Text = "+", Foreground = Form.Brush("NkTextTertiaryBrush"), VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(new TextBlock { Text = family, Style = Form.Style("NkBodyTextStyle"), Foreground = Form.Brush("NkTextSecondaryBrush"), VerticalAlignment = VerticalAlignment.Center });
        }
        else
        {
            foreach (var cap in caps) panel.Children.Add(Cap(cap));
            if (shortcut.Combos.Count > 1)
                panel.Children.Add(new TextBlock { Text = "…", Foreground = Form.Brush("NkTextTertiaryBrush"), VerticalAlignment = VerticalAlignment.Center });
        }
        if (shortcut.Combos.Count > 1 && shortcut.FamilyKey is null)
            ToolTipService.SetToolTip(panel, shortcut.KeysText);
        return panel;
    }

    static Border Cap(string text) => new()
    {
        Background = Form.Brush("NkBgSelectedBrush"),
        CornerRadius = (CornerRadius)Application.Current.Resources["NkCornerSm"],
        MinWidth = 24, MinHeight = 24, Padding = new Thickness(text.Length > 1 ? 6 : 0, 0, text.Length > 1 ? 6 : 0, 0),
        Child = new TextBlock
        {
            Text = text, Style = Form.Style("NkBodyStrongTextStyle"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        },
    };
}
