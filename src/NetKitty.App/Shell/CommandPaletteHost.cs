using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Shell;
using Windows.System;

namespace NetKitty.App.Shell;

/// The palette that drops from the top of the window, as Termius's Ctrl+K and Ctrl+J. The
/// new-tab launcher is the same palette on hosts. `PaletteModel` decides what it lists.
public sealed class CommandPaletteHost
{
    readonly MainWindow window;
    readonly Grid host;
    PaletteModel? model;

    readonly Border card;
    readonly TextBox field = new() { BorderThickness = new Thickness(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    readonly Button jumpChip;
    readonly TextBlock modeKey;
    readonly Button jumpToButton;
    readonly StackPanel list = new() { Spacing = 2 };
    readonly ScrollViewer scroller;
    readonly List<FrameworkElement> rows = new();

    static Brush Brush(string key) => global::NetKitty.App.Shell.ThemeBrushes.Get(key);
    static Style Style(string key) => (Style)Application.Current.Resources[key];

    public CommandPaletteHost(MainWindow window, Grid host)
    {
        this.window = window;
        this.host = host;
        AutomationProperties.SetAutomationId(field, "paletteField");
        field.Style = Style("NkTextBoxStyle");
        field.BorderThickness = new Thickness(0);
        field.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        // The field draws nothing of its own: the search row is its background.
        foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused",
                     "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused" })
            field.Resources[key] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        field.TextChanged += (_, _) => { if (model is not null) model.Query = field.Text; };
        field.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnFieldKey), true);

        jumpChip = new Button
        {
            Style = Style("NkChipButtonStyle"), MinHeight = 22, Padding = new Thickness(7, 0, 7, 0),
            Background = Brush("NkAccentSoftBrush"), FontSize = 12, Content = "Jump to",
        };
        jumpChip.Click += (_, _) => Switch(PaletteMode.Hosts);
        AutomationProperties.SetAutomationId(jumpChip, "paletteJumpChip");
        ToolTipService.SetToolTip(jumpChip, Shortcuts.Help("Back to hosts", ShortcutAction.CommandPalette));
        modeKey = new TextBlock { Style = Style("NkMicroTextStyle"), VerticalAlignment = VerticalAlignment.Center };

        var search = new Grid
        {
            // No ColumnSpacing: it would also pad the Jump-to chip's column while the chip is
            // collapsed, leaving a wide gap after the magnifier. Margins space what shows.
            Height = (double)Application.Current.Resources["NkSizeOmnibox"],
            Padding = new Thickness(12, 0, 12, 0), CornerRadius = (CornerRadius)Application.Current.Resources["NkCornerMd"],
            Background = Brush("NkBgSelectedBrush"),
        };
        search.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        search.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        search.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        search.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var magnifier = new FontIcon { Glyph = "", FontSize = 14, Foreground = Brush("NkAccentPrimaryBrush") };
        magnifier.Margin = new Thickness(0, 0, 8, 0);
        jumpChip.Margin = new Thickness(0, 0, 8, 0);
        modeKey.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(jumpChip, 1);
        Grid.SetColumn(field, 2);
        Grid.SetColumn(modeKey, 3);
        field.VerticalAlignment = VerticalAlignment.Center;
        search.Children.Add(magnifier);
        search.Children.Add(jumpChip);
        search.Children.Add(field);
        search.Children.Add(modeKey);

        jumpToButton = new Button
        {
            Style = Style("NkSecondaryButtonStyle"), MinHeight = 26, Padding = new Thickness(10, 0, 10, 0), FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Left,
            Content = $"Jump To   {Shortcuts.Combo(ShortcutAction.JumpTo)?.Text}",
            Foreground = Brush("NkTextSecondaryBrush"),
        };
        jumpToButton.Click += (_, _) => Switch(PaletteMode.JumpTo);
        AutomationProperties.SetAutomationId(jumpToButton, "paletteJumpTo");

        scroller = new ScrollViewer { Content = list, MaxHeight = 440, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(search);
        stack.Children.Add(jumpToButton);
        stack.Children.Add(scroller);

        card = new Border
        {
            Style = Style("NkOverlayStyle"),
            Width = (double)Application.Current.Resources["NkSizePalette"],
            Padding = new Thickness(12),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 82, 0, 20),
            Child = stack,
            Shadow = new ThemeShadow(),
            Translation = new System.Numerics.Vector3(0, 0, 32),
        };
        AutomationProperties.SetAutomationId(card, "commandPalette");
        card.PointerPressed += (_, e) => e.Handled = true;

        var backdrop = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Black) { Opacity = 0.06 } };
        backdrop.PointerPressed += (_, _) => Close();
        host.Children.Add(backdrop);
        host.Children.Add(card);
    }

    public bool IsOpen => model is not null;

    /// Opens on `mode`, or switches to it when already open.
    public void Open(PaletteMode mode, Action<HostRecord>? pickHost = null, string? prompt = null)
    {
        if (model is not null && pickHost is null)
        {
            if (model.Mode == mode) Close();
            else Switch(mode);
            return;
        }
        if (model is not null) model.PropertyChanged -= OnModelChanged;
        model = new PaletteModel(window.Model, mode, pickHost, prompt);
        model.PropertyChanged += OnModelChanged;
        model.Dismissed += Close;
        field.Text = "";
        host.Visibility = Visibility.Visible;
        Render();
        LiveMode.Focus(field);
    }

    public void Close()
    {
        if (model is null) return;
        model.PropertyChanged -= OnModelChanged;
        model = null;
        host.Visibility = Visibility.Collapsed;
        list.Children.Clear();
    }

    void Switch(PaletteMode mode)
    {
        if (model is null) return;
        model.SwitchMode(mode);
        field.Text = "";
        LiveMode.Focus(field);
    }

    void OnModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PaletteModel.Sections) or nameof(PaletteModel.Mode)) Render();
        else if (e.PropertyName == nameof(PaletteModel.Highlighted)) Highlight();
    }

    void OnFieldKey(object sender, KeyRoutedEventArgs e)
    {
        if (model is null) return;
        switch (e.Key)
        {
            case VirtualKey.Down: model.Move(1); e.Handled = true; break;
            case VirtualKey.Up: model.Move(-1); e.Handled = true; break;
            case VirtualKey.Enter: model.Activate(); e.Handled = true; break;
            case VirtualKey.Escape: Close(); e.Handled = true; break;
            case VirtualKey.Back when field.Text.Length == 0:
                if (model.BackspaceInEmptyField()) e.Handled = true;
                break;
        }
    }

    void Render()
    {
        if (model is null) return;
        field.PlaceholderText = model.Placeholder;
        jumpChip.Visibility = model.Mode == PaletteMode.JumpTo ? Visibility.Visible : Visibility.Collapsed;
        jumpToButton.Visibility = model.Mode == PaletteMode.Hosts && model.CanSwitchMode ? Visibility.Visible : Visibility.Collapsed;
        modeKey.Text = model.ModeKey;
        list.Children.Clear();
        rows.Clear();
        if (model.Flat.Count == 0)
        {
            list.Children.Add(new TextBlock
            {
                Text = model.EmptyText, Style = Style("NkBodyTextStyle"), Foreground = Brush("NkTextSecondaryBrush"),
                Margin = new Thickness(12),
            });
        }
        var first = true;
        var index = 0;
        foreach (var section in model.Sections)
        {
            if (!first) list.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 4, 0, 4), Background = Brush("NkBorderSubtleBrush") });
            first = false;
            list.Children.Add(new TextBlock
            {
                Text = section.Title, Style = Style("NkCaptionTextStyle"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Margin = new Thickness(8, 2, 8, 2),
            });
            foreach (var entry in section.Entries)
            {
                var row = Row(entry, index++);
                rows.Add(row);
                list.Children.Add(row);
            }
        }
        Highlight();
    }

    FrameworkElement Row(PaletteEntry entry, int index)
    {
        var grid = new Grid { ColumnSpacing = 8, Height = 30, Padding = new Thickness(8, 0, 8, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        FrameworkElement badge = entry.Host is { } host
            ? HostBadge.Small(host)
            : new FontIcon { Glyph = entry.Glyph, FontSize = 12, Width = 20 };
        var title = new TextBlock { Text = entry.Title, Style = Style("NkBodyTextStyle"), VerticalAlignment = VerticalAlignment.Center };
        var subtitle = new TextBlock { Text = entry.Subtitle, Style = Style("NkCaptionTextStyle"), Foreground = Brush("NkTextTertiaryBrush"), TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(title, 1);
        Grid.SetColumn(subtitle, 2);
        grid.Children.Add(badge);
        grid.Children.Add(title);
        grid.Children.Add(subtitle);
        if (entry.Shortcut is { } shortcut)
        {
            var cap = Keycap.Make(shortcut);
            Grid.SetColumn(cap, 3);
            grid.Children.Add(cap);
        }
        var button = new Button
        {
            Style = Style("NkToolbarButtonStyle"), Content = grid, Padding = new Thickness(0), MinHeight = 30,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsTabStop = false, Tag = (title, badge),
        };
        AutomationProperties.SetAutomationId(button, "paletteRow");
        AutomationProperties.SetName(button, entry.Subtitle.Length > 0 ? $"{entry.Title}, {entry.Subtitle}" : entry.Title);
        button.Click += (_, _) => model?.Activate(index);
        button.PointerEntered += (_, _) => { if (model is not null) model.Highlighted = index; };
        return button;
    }

    void Highlight()
    {
        if (model is null) return;
        for (var i = 0; i < rows.Count; i++)
        {
            var on = i == model.Highlighted;
            var row = (Button)rows[i];
            row.Background = on ? Brush("NkBgSelectedBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var (title, badge) = ((TextBlock, FrameworkElement))row.Tag;
            title.Foreground = on ? Brush("NkAccentPrimaryBrush") : Brush("NkTextPrimaryBrush");
            if (badge is FontIcon icon) icon.Foreground = on ? Brush("NkAccentPrimaryBrush") : Brush("NkTextSecondaryBrush");
            AutomationSelection.Set(row, on);
            if (on) row.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5 });
        }
    }
}

/// A keycap: "Ctrl+Shift+T" drawn as one small raised label, as in Settings → Shortcuts.
public static class Keycap
{
    public static FrameworkElement Make(string text)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        foreach (var part in text.Split('+'))
        {
            panel.Children.Add(new Border
            {
                Background = global::NetKitty.App.Shell.ThemeBrushes.Get("NkBgSelectedBrush"),
                BorderBrush = global::NetKitty.App.Shell.ThemeBrushes.Get("NkBorderSubtleBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1, 5, 1),
                MinWidth = 20,
                Child = new TextBlock
                {
                    Text = part, FontSize = (double)Application.Current.Resources["NkFontMicro"],
                    Foreground = global::NetKitty.App.Shell.ThemeBrushes.Get("NkTextSecondaryBrush"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
            });
        }
        return panel;
    }
}

/// A host's small square badge with its initial. The vault area draws the real OS badges;
/// this keeps the palette free of a dependency on them.
public static class HostBadge
{
    public static FrameworkElement Small(HostRecord host) => new Border
    {
        Width = 20, Height = 20, CornerRadius = new CornerRadius(5),
        Background = global::NetKitty.App.Shell.ThemeBrushes.Get("NkOsGenericBrush"),
        Child = new TextBlock
        {
            Text = host.Label.Length > 0 ? host.Label[..1].ToUpperInvariant() : "?",
            FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = global::NetKitty.App.Shell.ThemeBrushes.Get("NkTextOnAccentBrush"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        },
    };
}
