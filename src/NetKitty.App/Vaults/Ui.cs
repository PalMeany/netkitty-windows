using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI.Text;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Vault;

namespace NetKitty.App.Vaults;

/// The Vaults tab's building blocks. The tab is built in code from the design tokens: brushes
/// are read for the theme in effect, and the whole tab is rebuilt when the theme changes (see
/// `VaultsView`), which gives the same result as `{ThemeResource}` in XAML.
static class Nk
{
    /// The theme the tab is drawn in now. `VaultsView` keeps it current.
    public static ElementTheme Theme { get; set; } = ElementTheme.Dark;

    static readonly SolidColorBrush Clear = new(Colors.Transparent);
    public static Brush Transparent => Clear;

    /// A `Nk…Brush` token for the theme in effect.
    public static Brush B(string key)
    {
        var themeKey = Theme == ElementTheme.Light ? "Light" : "Dark";
        if (Find(Application.Current.Resources, themeKey, key) is Brush brush) return brush;
        return Application.Current.Resources.TryGetValue(key, out var value) && value is Brush b ? b : Clear;
    }

    static object? Find(ResourceDictionary dictionary, string theme, string key)
    {
        if (dictionary.ThemeDictionaries.TryGetValue(theme, out var themed) && themed is ResourceDictionary td
            && td.TryGetValue(key, out var value))
            return value;
        foreach (var merged in dictionary.MergedDictionaries)
            if (Find(merged, theme, key) is { } found) return found;
        return null;
    }

    /// A `Nk…` number token: a space, radius, size or font size.
    public static double D(string key, double fallback = 0) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is double d ? d : fallback;

    public static double SpaceXs => D("NkSpaceXs", 4);
    public static double SpaceSm => D("NkSpaceSm", 8);
    public static double SpaceMd => D("NkSpaceMd", 12);
    public static double SpaceLg => D("NkSpaceLg", 16);
    public static double SpaceXl => D("NkSpaceXl", 20);
    public static double SpaceXxl => D("NkSpaceXxl", 24);
    public static double RadiusSm => D("NkRadiusSm", 6);
    public static double RadiusMd => D("NkRadiusMd", 8);
    public static double RadiusLg => D("NkRadiusLg", 10);
    /// The shared `NkCornerRadius…` resources from Styles.xaml.
    public static CornerRadius CornerSm => Corner("NkCornerRadiusSm", RadiusSm);
    public static CornerRadius CornerMd => Corner("NkCornerRadiusMd", RadiusMd);
    public static CornerRadius CornerLg => Corner("NkCornerRadiusLg", RadiusLg);

    static CornerRadius Corner(string key, double fallback) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is CornerRadius radius ? radius : new CornerRadius(fallback);

    public static double FontTitle => D("NkFontTitle", 15);
    public static double FontBody => D("NkFontBody", 14);
    public static double FontTable => D("NkFontTable", 13);
    public static double FontCaption => D("NkFontCaption", 12);
    public static double FontMicro => D("NkFontMicro", 11);
    public static double FieldHeight => D("NkSizeField", 34);
    public static double CardHeight => D("NkSizeCard", 54);
    public static double CardIcon => D("NkSizeCardIcon", 36);
    public static double CardMinWidth => D("NkSizeCardMinWidth", 230);
    public static double RowHeight => D("NkSizeRow", 54);
    public static double SidebarWidth => D("NkSizeSidebarWidth", 176);
    public static double InspectorWidth => D("NkSizeInspectorWidth", 330);
    public static double OmniboxHeight => D("NkSizeOmnibox", 38);

    public static FontFamily Mono =>
        Application.Current.Resources.TryGetValue("NkFontMono", out var f) && f is FontFamily family ? family : new FontFamily("Consolas");

    public static readonly FontFamily Icons = new("Segoe Fluent Icons");

    // Segoe Fluent Icons glyphs, in place of the Mac's SF Symbols.
    public const string GlyphAdd = "";
    public const string GlyphClose = "";
    public const string GlyphEdit = "";
    public const string GlyphDelete = "";
    public const string GlyphSearch = "";
    public const string GlyphCopy = "";
    public const string GlyphLock = "";
    public const string GlyphKey = "";
    public const string GlyphTerminal = "";
    public const string GlyphFolder = "";
    public const string GlyphChevronRight = "";
    public const string GlyphChevronDown = "";
    public const string GlyphChevronUp = "";
    public const string GlyphForwards = "";
    public const string GlyphSnippet = "";
    public const string GlyphShield = "";
    public const string GlyphHistory = "";
    public const string GlyphPerson = "";
    public const string GlyphPeople = "";
    public const string GlyphIdentity = "";
    public const string GlyphGroup = "";
    public const string GlyphList = "";
    public const string GlyphSort = "";
    public const string GlyphTag = "";
    public const string GlyphImport = "";
    public const string GlyphInfo = "";
    public const string GlyphWarning = "";
    public const string GlyphCheck = "";
    public const string GlyphPlay = "";
    public const string GlyphStop = "";
    public const string GlyphRefresh = "";
    public const string GlyphMore = "";
    public const string GlyphClosePane = "";
    public const string GlyphServer = "";
    public const string GlyphGlobe = "";
    public const string GlyphPc = "";
    public const string GlyphConnect = "";
    public const string GlyphCloud = "";
    public const string GlyphDrive = "";
    public const string GlyphUsb = "";
    public const string GlyphLink = "";
    public const string GlyphLightning = "";
    public const string GlyphCertificate = "";
    public const string GlyphFido = "";
    public const string GlyphSync = "";
    public const string GlyphClock = "";
    public const string GlyphFilter = "";
    public const string GlyphUp = "";
    public const string GlyphDown = "";
    public const string GlyphShare = "";
    public const string GlyphMove = "";
    public const string GlyphOpenFile = "";
    public const string GlyphNumber = "";
    public const string GlyphHeart = "";
    public const string GlyphNote = "";
    public const string GlyphPackage = "";
    public const string GlyphConflict = "";

    public static T Id<T>(this T element, string id) where T : UIElement
    {
        AutomationProperties.SetAutomationId(element, id);
        return element;
    }

    public static T Named<T>(this T element, string name) where T : UIElement
    {
        AutomationProperties.SetName(element, name);
        return element;
    }

    public static T Tip<T>(this T element, string tip) where T : DependencyObject
    {
        ToolTipService.SetToolTip(element, tip);
        return element;
    }

    public static Thickness T(double all) => new(all);
    public static Thickness T(double h, double v) => new(h, v, h, v);
    public static Thickness T(double l, double t, double r, double b) => new(l, t, r, b);

    public static TextBlock Text(string text, double? size = null, string brush = "NkTextPrimaryBrush",
        bool semibold = false, bool wrap = false, bool mono = false, bool select = false)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = size ?? FontBody,
            Foreground = B(brush),
            TextWrapping = wrap ? TextWrapping.WrapWholeWords : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            IsTextSelectionEnabled = select,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (semibold) block.FontWeight = FontWeights.SemiBold;
        if (mono) block.FontFamily = Mono;
        return block;
    }

    public static TextBlock Caption(string text, string brush = "NkTextSecondaryBrush", bool wrap = true) =>
        Text(text, FontCaption, brush, wrap: wrap);

    public static FontIcon Icon(string glyph, double size = 14, string brush = "NkTextSecondaryBrush") => new()
    {
        Glyph = glyph,
        FontFamily = Icons,
        FontSize = size,
        Foreground = B(brush),
        VerticalAlignment = VerticalAlignment.Center,
    };

    public static StackPanel Row(double spacing, params UIElement[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    public static StackPanel Column(double spacing, params UIElement[] children)
    {
        var panel = new StackPanel { Spacing = spacing };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    /// A grid with `*` and `Auto` columns: "*,auto" style specs.
    public static Grid Columns(string spec, params UIElement[] children)
    {
        var grid = new Grid { ColumnSpacing = SpaceSm };
        var parts = spec.Split(',');
        foreach (var part in parts)
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = part.Trim() switch
                {
                    "*" => new GridLength(1, GridUnitType.Star),
                    "auto" => GridLength.Auto,
                    var n => new GridLength(double.Parse(n, System.Globalization.CultureInfo.InvariantCulture)),
                },
            });
        for (var i = 0; i < children.Length; i++)
        {
            Grid.SetColumn((FrameworkElement)children[i], Math.Min(i, parts.Length - 1));
            grid.Children.Add(children[i]);
        }
        return grid;
    }

    public static Border Divider(bool vertical = false) => new()
    {
        Background = B("NkBorderSubtleBrush"),
        Width = vertical ? 1 : double.NaN,
        Height = vertical ? double.NaN : 1,
    };

    // MARK: Buttons

    /// Sets a button's colours for rest, hover, press and disabled, as lightweight styling.
    static void Paint(Button button, string background, string hover, string foreground, string? border = null)
    {
        button.Background = B(background);
        button.Foreground = B(foreground);
        button.BorderBrush = border is null ? Clear : B(border);
        button.Resources["ButtonBackgroundPointerOver"] = B(hover);
        button.Resources["ButtonBackgroundPressed"] = B(hover);
        button.Resources["ButtonForegroundPointerOver"] = B(foreground);
        button.Resources["ButtonForegroundPressed"] = B(foreground);
        button.Resources["ButtonBorderBrushPointerOver"] = border is null ? Clear : B(border);
        button.Resources["ButtonBorderBrushPressed"] = border is null ? Clear : B(border);
        button.Resources["ButtonBackgroundDisabled"] = B("NkBgHoverBrush");
        button.Resources["ButtonForegroundDisabled"] = B("NkTextTertiaryBrush");
        button.Resources["ButtonBorderBrushDisabled"] = Clear;
    }

    static object Label(string? glyph, string text, double iconSize = 13)
    {
        if (glyph is null) return text;
        return Row(SpaceSm, Icon(glyph, iconSize, "NkTextPrimaryBrush"), new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
    }

    /// The teal button that does the main thing, as `NKPrimaryButtonStyle`.
    public static Button Primary(string text, Action action, string id, bool wide = false)
    {
        var button = new Button
        {
            Content = text,
            CornerRadius = new CornerRadius(RadiusMd),
            Padding = T(SpaceLg, 7),
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = wide ? HorizontalAlignment.Stretch : HorizontalAlignment.Left,
            MinHeight = FieldHeight,
        };
        Paint(button, "NkAccentFillBrush", "NkAccentFillHoverBrush", "NkTextOnAccentBrush");
        button.Click += (_, _) => action();
        return button.Id(id);
    }

    /// A quiet button with a border, as `NKNeutralWideButtonStyle`.
    public static Button Neutral(string text, Action action, string id, bool wide = false, bool danger = false)
    {
        var button = new Button
        {
            Content = text,
            CornerRadius = new CornerRadius(RadiusMd),
            Padding = T(SpaceLg, 7),
            HorizontalAlignment = wide ? HorizontalAlignment.Stretch : HorizontalAlignment.Left,
            MinHeight = FieldHeight,
            BorderThickness = T(1),
        };
        Paint(button, "NkBgSurfaceBrush", "NkBgHoverBrush", danger ? "NkAccentDangerBrush" : "NkTextPrimaryBrush", "NkBorderInputBrush");
        button.Click += (_, _) => action();
        return button.Id(id);
    }

    /// An icon and a word on the section toolbar, as `NKToolbarButtonStyle`.
    public static Button Toolbar(string glyph, string text, Action action, string id)
    {
        var button = new Button
        {
            Content = Label(glyph, text),
            CornerRadius = new CornerRadius(RadiusMd),
            Padding = T(SpaceSm, 6),
            BorderThickness = T(0),
        };
        Paint(button, "NkBgSidebarBrush", "NkBgHoverBrush", "NkTextPrimaryBrush");
        button.Click += (_, _) => action();
        // A glyph and a label inside a panel give the button no UIA name of its own.
        return button.Id(id).Named(text);
    }

    /// A glyph alone, as `NKIconButtonStyle`.
    public static Button IconButton(string glyph, string tip, Action action, string id, string brush = "NkTextSecondaryBrush")
    {
        var button = new Button
        {
            Content = Icon(glyph, 13, brush),
            Width = 30,
            Height = 30,
            Padding = T(0),
            CornerRadius = new CornerRadius(RadiusSm),
            BorderThickness = T(0),
        };
        Paint(button, "NkTransparent", "NkBgHoverBrush", brush);
        button.Background = Clear;
        button.Click += (_, _) => action();
        return button.Tip(tip).Named(tip).Id(id);
    }

    /// Words in the accent colour that act, as the Mac's plain `Button`s in text.
    public static HyperlinkButton Link(string text, Action action, string id, string brush = "NkAccentPrimaryBrush")
    {
        var link = new HyperlinkButton
        {
            Content = text,
            Foreground = B(brush),
            Padding = T(0),
            FontSize = FontBody,
        };
        link.Resources["HyperlinkButtonForegroundPointerOver"] = B(brush);
        link.Resources["HyperlinkButtonForegroundPressed"] = B(brush);
        link.Resources["HyperlinkButtonBackgroundPointerOver"] = Clear;
        link.Resources["HyperlinkButtonBackgroundPressed"] = Clear;
        link.Click += (_, _) => action();
        return link.Id(id);
    }

    /// The main button with a menu beside it: "+ New host ⌄".
    public static SplitButton Split(string text, Action action, MenuFlyout menu, string id)
    {
        var split = new SplitButton
        {
            Content = Label(GlyphAdd, text, 12),
            Flyout = menu,
            CornerRadius = new CornerRadius(RadiusMd),
            Background = B("NkBgSelectedBrush"),
            Foreground = B("NkTextPrimaryBrush"),
            BorderThickness = T(0),
        };
        split.Resources["SplitButtonBackgroundPointerOver"] = B("NkBgHoverBrush");
        split.Resources["SplitButtonBackgroundPressed"] = B("NkBgHoverBrush");
        split.Resources["SplitButtonForegroundPointerOver"] = B("NkTextPrimaryBrush");
        split.Click += (_, _) => action();
        return split.Id(id).Named(text);
    }

    public static MenuFlyoutItem Item(string text, Action action, string? glyph = null, bool enabled = true, bool danger = false)
    {
        var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
        if (glyph is not null) item.Icon = new FontIcon { Glyph = glyph, FontFamily = Icons };
        if (danger) item.Foreground = B("NkAccentDangerBrush");
        item.Click += (_, _) => action();
        return item;
    }

    public static MenuFlyout Menu(params MenuFlyoutItemBase?[] items)
    {
        var menu = new MenuFlyout();
        foreach (var item in items)
            if (item is not null) menu.Items.Add(item);
        return menu;
    }

    public static MenuFlyoutSeparator Separator() => new();

    // MARK: Badges

    /// The coloured square on a host card, with the system's letter or a server glyph.
    public static Border OsBadge(HostOS os, double? size = null)
    {
        var side = size ?? CardIcon;
        UIElement content = os.Glyph().Length == 0
            ? Icon(os == HostOS.Macos ? GlyphPc : GlyphServer, side * 0.42, "NkTextOnAccentBrush")
            : new TextBlock
            {
                Text = os.Glyph(),
                FontSize = side * (os.Glyph().Length > 2 ? 0.3 : 0.42),
                FontWeight = FontWeights.Bold,
                Foreground = B("NkTextOnAccentBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        return Square(content, os.BrushKey(), side);
    }

    public static Border HostBadge(HostRecord host, double? size = null) => OsBadge(HostOSGuess.Guess(host.Label, host.Tags), size);

    /// A square with a symbol, for groups, keys and other items.
    public static Border SymbolBadge(string glyph, string brush = "NkIconGroupBrush", double? size = null)
    {
        var side = size ?? CardIcon;
        return Square(Icon(glyph, side * 0.42, "NkTextOnAccentBrush"), brush, side);
    }

    static Border Square(UIElement content, string brush, double side)
    {
        if (content is FrameworkElement fe)
        {
            fe.HorizontalAlignment = HorizontalAlignment.Center;
            fe.VerticalAlignment = VerticalAlignment.Center;
        }
        return new Border
        {
            Width = side,
            Height = side,
            CornerRadius = new CornerRadius(side * 0.22),
            Background = B(brush),
            Child = content,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    /// "Groups", "Hosts": the titles above each block of cards.
    public static TextBlock SectionTitle(string title) =>
        new() { Text = title, FontSize = FontTitle, FontWeight = FontWeights.SemiBold, Foreground = B("NkTextPrimaryBrush"), Margin = T(0, SpaceSm, 0, 0) };

    /// An icon in a square, a title, a line, and maybe a button: `NKEmptyState`.
    public static FrameworkElement EmptyState(string glyph, string title, string message, params UIElement[] actions)
    {
        var column = Column(SpaceSm);
        column.HorizontalAlignment = HorizontalAlignment.Center;
        column.VerticalAlignment = VerticalAlignment.Center;
        column.MaxWidth = 380;
        column.Margin = T(0, 60, 0, 0);
        var square = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(RadiusLg),
            Background = B("NkBgSelectedBrush"),
            Child = Icon(glyph, 20, "NkTextSecondaryBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        ((FontIcon)square.Child).HorizontalAlignment = HorizontalAlignment.Center;
        column.Children.Add(square);
        var heading = Text(title, FontTitle, semibold: true);
        heading.HorizontalAlignment = HorizontalAlignment.Center;
        column.Children.Add(heading);
        var line = Text(message, FontBody, "NkTextSecondaryBrush", wrap: true);
        line.TextAlignment = TextAlignment.Center;
        line.HorizontalAlignment = HorizontalAlignment.Center;
        column.Children.Add(line);
        if (actions.Length > 0)
        {
            var row = Row(SpaceSm, actions);
            row.HorizontalAlignment = HorizontalAlignment.Center;
            row.Margin = T(0, SpaceSm, 0, 0);
            column.Children.Add(row);
        }
        return column.Id("emptyState");
    }

    /// A message in colour with an icon, as `NKNotice`.
    public static FrameworkElement Notice(string text, string brush = "NkAccentWarningBrush", string glyph = GlyphWarning)
    {
        var icon = Icon(glyph, 12, brush);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = T(0, 2, 0, 0);
        return Columns("auto,*", icon, Text(text, FontCaption, brush, wrap: true));
    }

    /// The red line under a form when saving failed.
    public static TextBlock? FormError(string? message) =>
        message is null ? null : Text(message, FontCaption, "NkAccentDangerBrush", wrap: true).Id("formError");

    /// A text box with no chrome of its own, for use inside a field's border.
    public static TextBox BareTextBox(string text, string placeholder)
    {
        var box = new TextBox
        {
            Text = text,
            PlaceholderText = placeholder,
            BorderThickness = T(0),
            Background = Clear,
            Padding = T(0, 6),
            MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = FontBody,
            IsSpellCheckEnabled = false,
            IsTextPredictionEnabled = false,
        };
        foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBackgroundDisabled" })
            box.Resources[key] = Clear;
        foreach (var key in new[] { "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused", "TextControlBorderBrushDisabled" })
            box.Resources[key] = Clear;
        box.Resources["TextControlForeground"] = B("NkTextPrimaryBrush");
        box.Resources["TextControlForegroundFocused"] = B("NkTextPrimaryBrush");
        box.Resources["TextControlForegroundPointerOver"] = B("NkTextPrimaryBrush");
        box.Resources["TextControlPlaceholderForeground"] = B("NkTextTertiaryBrush");
        box.Resources["TextControlPlaceholderForegroundFocused"] = B("NkTextTertiaryBrush");
        box.Resources["TextControlPlaceholderForegroundPointerOver"] = B("NkTextTertiaryBrush");
        box.Resources["TextControlSelectionHighlightColor"] = B("NkAccentFillBrush");
        HideDeleteButton(box);
        return box;
    }

    /// Takes out the TextBox's own ✕ (its template's DeleteButton). Bare boxes sit in rows
    /// that draw their own chrome, and the search rows have a clear button of their own, so
    /// the built-in one showed as a second ✕ while the box had focus. The visual states only
    /// toggle its Visibility, so a zero width keeps it out for good.
    public static void HideDeleteButton(TextBox box)
    {
        box.Loaded += (_, _) =>
        {
            if (FindNamed(box, "DeleteButton") is not Button delete) return;
            delete.Width = 0;
            delete.MinWidth = 0;
            delete.Margin = T(0);
            delete.Opacity = 0;
            delete.IsHitTestVisible = false;
            delete.IsTabStop = false;
            AutomationProperties.SetAccessibilityView(delete, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        };
    }

    static FrameworkElement? FindNamed(DependencyObject root, string name)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement fe && fe.Name == name) return fe;
            if (FindNamed(child, name) is { } found) return found;
        }
        return null;
    }

    /// Runs on Enter in a text box.
    public static void OnEnter(this UIElement element, Action action) =>
        element.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            action();
        };

    public static void CopyText(string text)
    {
        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
    }
}

/// Cards in an adaptive grid, as `LazyVGrid(.adaptive(minimum:))`: as many columns of at least
/// `MinItemWidth` as fit, each as wide as the rest; or one full-width column for List.
sealed class AdaptiveGrid : Panel
{
    public double MinItemWidth { get; set; } = 230;
    public double Spacing { get; set; } = 12;
    public double RowSpacing { get; set; } = 12;
    public bool SingleColumn { get; set; }

    int ColumnCount(double width) =>
        SingleColumn || double.IsInfinity(width) ? 1 : Math.Max(1, (int)((width + Spacing) / (MinItemWidth + Spacing)));

    protected override Size MeasureOverride(Size available)
    {
        var columns = ColumnCount(available.Width);
        var width = double.IsInfinity(available.Width) ? MinItemWidth : (available.Width - Spacing * (columns - 1)) / columns;
        double height = 0, rowHeight = 0;
        for (var i = 0; i < Children.Count; i++)
        {
            Children[i].Measure(new Size(width, double.PositiveInfinity));
            rowHeight = Math.Max(rowHeight, Children[i].DesiredSize.Height);
            if (i % columns == columns - 1 || i == Children.Count - 1)
            {
                height += rowHeight + (i == Children.Count - 1 ? 0 : RowSpacing);
                rowHeight = 0;
            }
        }
        return new Size(double.IsInfinity(available.Width) ? width : available.Width, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var columns = ColumnCount(final.Width);
        var width = (final.Width - Spacing * (columns - 1)) / columns;
        double y = 0, rowHeight = 0;
        for (var i = 0; i < Children.Count; i++)
        {
            var column = i % columns;
            rowHeight = Math.Max(rowHeight, Children[i].DesiredSize.Height);
            Children[i].Arrange(new Rect(column * (width + Spacing), y, width, Children[i].DesiredSize.Height));
            if (column == columns - 1)
            {
                y += rowHeight + RowSpacing;
                rowHeight = 0;
            }
        }
        return final;
    }
}

/// Chips and other small things left to right, wrapping onto new lines, as `FlowLayout`.
sealed class FlowPanel : Panel
{
    public double Spacing { get; set; } = 4;

    protected override Size MeasureOverride(Size available)
    {
        double x = 0, y = 0, line = 0, widest = 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = child.DesiredSize;
            if (x + size.Width > available.Width && x > 0)
            {
                x = 0;
                y += line + Spacing;
                line = 0;
            }
            x += size.Width + Spacing;
            widest = Math.Max(widest, x);
            line = Math.Max(line, size.Height);
        }
        return new Size(double.IsInfinity(available.Width) ? widest : available.Width, y + line);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double x = 0, y = 0, line = 0;
        foreach (var child in Children)
        {
            var size = child.DesiredSize;
            if (x + size.Width > final.Width && x > 0)
            {
                x = 0;
                y += line + Spacing;
                line = 0;
            }
            child.Arrange(new Rect(x, y, size.Width, size.Height));
            x += size.Width + Spacing;
            line = Math.Max(line, size.Height);
        }
        return final;
    }
}

/// Two or three choices side by side, the chosen one filled with the accent, as `NKSegments`.
sealed class Segmented<T> : Grid
{
    readonly List<(T Value, Button Button)> options = [];
    public T Selected { get; private set; }
    public event Action<T>? Changed;

    public Segmented(IEnumerable<(T Value, string Title)> choices, T selected, string id)
    {
        Selected = selected;
        Background = Nk.B("NkBgSelectedBrush");
        CornerRadius = Nk.CornerMd;
        Padding = Nk.T(3);
        ColumnSpacing = 2;
        var index = 0;
        foreach (var (value, title) in choices)
        {
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var button = new Button
            {
                Content = title,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                CornerRadius = Nk.CornerSm,
                BorderThickness = Nk.T(0),
                Padding = Nk.T(Nk.SpaceSm, 5),
            };
            AutomationProperties.SetAutomationId(button, $"{id}.{title}");
            button.Click += (_, _) => Select(value, notify: true);
            SetColumn(button, index++);
            Children.Add(button);
            options.Add((value, button));
        }
        AutomationProperties.SetAutomationId(this, id);
        Paint();
    }

    public void Select(T value, bool notify)
    {
        Selected = value;
        Paint();
        if (notify) Changed?.Invoke(value);
    }

    void Paint()
    {
        foreach (var (value, button) in options)
        {
            var on = EqualityComparer<T>.Default.Equals(value, Selected);
            button.Background = on ? Nk.B("NkAccentFillBrush") : Nk.Transparent;
            button.Foreground = on ? Nk.B("NkTextOnAccentBrush") : Nk.B("NkTextPrimaryBrush");
            button.Resources["ButtonBackgroundPointerOver"] = on ? Nk.B("NkAccentFillHoverBrush") : Nk.B("NkBgHoverBrush");
            button.Resources["ButtonForegroundPointerOver"] = on ? Nk.B("NkTextOnAccentBrush") : Nk.B("NkTextPrimaryBrush");
            button.Resources["ButtonBackgroundPressed"] = on ? Nk.B("NkAccentFillHoverBrush") : Nk.B("NkBgHoverBrush");
            button.Resources["ButtonForegroundPressed"] = on ? Nk.B("NkTextOnAccentBrush") : Nk.B("NkTextPrimaryBrush");
            AutomationProperties.SetItemStatus(button, on ? "Selected" : "");
        }
    }
}
