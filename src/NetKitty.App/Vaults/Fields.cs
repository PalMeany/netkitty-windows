using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

using NetKitty.Logic.Vault;

namespace NetKitty.App.Vaults;

/// The inspector's fields, as Termius draws them: no label beside them, an icon and a
/// placeholder inside, the field's name above once it is filled.
static class Fields
{
    static Border Frame(UIElement content) => new()
    {
        BorderBrush = Nk.B("NkBorderInputBrush"),
        BorderThickness = Nk.T(1),
        CornerRadius = Nk.CornerMd,
        Padding = Nk.T(Nk.SpaceSm, 0),
        MinHeight = Nk.FieldHeight,
        Child = content,
    };

    /// A text field, as `NKField`. `changed` gets every edit.
    public static FrameworkElement Text(string? glyph, string prompt, string text, Action<string> changed, string id,
        string? title = null, Action? enter = null, bool readOnly = false)
    {
        var box = Nk.BareTextBox(text, prompt).Id(id).Named(title ?? prompt.TrimEnd(' ', '*'));
        box.IsReadOnly = readOnly;
        var label = Label(title ?? prompt.TrimEnd(' ', '*'), text.Length > 0);
        box.TextChanged += (_, _) =>
        {
            label.Visibility = box.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            changed(box.Text);
        };
        if (enter is not null) box.OnEnter(enter);
        return Labelled(label, Frame(WithIcon(glyph, box)));
    }

    /// A password or passphrase, with an eye to show it.
    public static FrameworkElement Secret(string? glyph, string prompt, string text, Action<string> changed, string id, Action? enter = null)
    {
        var box = new PasswordBox
        {
            Password = text,
            PlaceholderText = prompt,
            BorderThickness = Nk.T(0),
            Background = Nk.Transparent,
            Padding = Nk.T(0, 6),
            MinHeight = 0,
            PasswordRevealMode = PasswordRevealMode.Peek,
            VerticalAlignment = VerticalAlignment.Center,
        }.Id(id).Named(prompt);
        foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused",
                     "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused" })
            box.Resources[key] = Nk.Transparent;
        box.Resources["TextControlPlaceholderForeground"] = Nk.B("NkTextTertiaryBrush");
        box.PasswordChanged += (_, _) => changed(box.Password);
        if (enter is not null) box.OnEnter(enter);
        return Frame(WithIcon(glyph, box));
    }

    /// Multi-line text: a script, a key, a certificate.
    public static TextBox Multiline(string prompt, string text, Action<string> changed, string id, double height = 140, bool mono = true)
    {
        var box = new TextBox
        {
            Text = text,
            PlaceholderText = prompt,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = height,
            MaxHeight = Math.Max(height, 320),
            FontSize = Nk.FontTable,
            IsSpellCheckEnabled = false,
            CornerRadius = Nk.CornerMd,
            BorderBrush = Nk.B("NkBorderInputBrush"),
            Background = Nk.Transparent,
        }.Id(id).Named(prompt.TrimEnd(' ', '*'));
        if (mono) box.FontFamily = Nk.Mono;
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        box.Resources["TextControlBackgroundFocused"] = Nk.Transparent;
        box.Resources["TextControlBackgroundPointerOver"] = Nk.Transparent;
        box.Resources["TextControlBorderBrushFocused"] = Nk.B("NkAccentPrimaryBrush");
        // The TextBox keeps line breaks as a bare \r: hand on \n, as the core and OpenSSH read them.
        box.TextChanged += (_, _) => changed(LineEnds.Unix(box.Text));
        return box;
    }

    /// A choice that looks like a field, as `NKPickerField`: a menu of the options and None.
    public static FrameworkElement Picker<T>(string glyph, string prompt, T? selected, IEnumerable<(T Value, string Title)> options,
        Action<T?> changed, string? noneTitle = "None", string? title = null, bool noneIsChoice = false, string? id = null)
    {
        var list = options.ToList();
        var current = list.FirstOrDefault(o => EqualityComparer<T?>.Default.Equals(o.Value, selected));
        var hasCurrent = selected is not null && list.Any(o => EqualityComparer<T?>.Default.Equals(o.Value, selected));
        var name = title ?? prompt.TrimEnd(' ', '*');
        var shown = Nk.Text(hasCurrent ? current.Title : noneIsChoice && noneTitle is not null ? noneTitle : prompt, Nk.FontBody,
            hasCurrent || noneIsChoice ? "NkTextPrimaryBrush" : "NkTextTertiaryBrush");
        var content = Nk.Columns("auto,*,auto", Nk.Icon(glyph, 12, "NkTextTertiaryBrush"), shown, Nk.Icon(Nk.GlyphChevronDown, 10, "NkTextTertiaryBrush"));
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = Nk.Transparent,
            BorderBrush = Nk.B("NkBorderInputBrush"),
            BorderThickness = Nk.T(1),
            CornerRadius = Nk.CornerMd,
            MinHeight = Nk.FieldHeight,
            Padding = Nk.T(Nk.SpaceSm, 0),
        }.Id(id ?? "picker." + name).Named(name);
        button.Resources["ButtonBackgroundPointerOver"] = Nk.B("NkBgHoverBrush");
        button.Resources["ButtonBackgroundPressed"] = Nk.B("NkBgHoverBrush");
        button.Resources["ButtonBorderBrushPointerOver"] = Nk.B("NkBorderInputBrush");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(button, hasCurrent ? current.Title : noneTitle ?? "");
        var menu = new MenuFlyout();
        if (noneTitle is not null)
        {
            menu.Items.Add(Nk.Item(noneTitle, () => changed(default)));
            if (list.Count > 0) menu.Items.Add(Nk.Separator());
        }
        foreach (var (value, text) in list) menu.Items.Add(Nk.Item(text, () => changed(value)));
        button.Flyout = menu;
        return Labelled(Label(name, hasCurrent && name.Length > 0), button);
    }

    /// Tags as chips, with a field to add one, as `NKTagField`.
    public static FrameworkElement Tags(IReadOnlyList<string> tags, Action<string> add, Action<string> remove, string id = "hostTags")
    {
        var column = Nk.Column(Nk.SpaceXs);
        var chips = new FlowPanel { Spacing = 4 };
        foreach (var tag in tags)
        {
            var close = new Button
            {
                Content = Nk.Icon(Nk.GlyphClose, 8, "NkTextPrimaryBrush"),
                Padding = Nk.T(2),
                MinWidth = 0,
                MinHeight = 0,
                Background = Nk.Transparent,
                BorderThickness = Nk.T(0),
            }.Named($"Remove {tag}").Id($"tag.remove.{tag}");
            close.Click += (_, _) => remove(tag);
            chips.Children.Add(new Border
            {
                Background = Nk.B("NkAccentSoftBrush"),
                CornerRadius = new CornerRadius(10),
                Padding = Nk.T(7, 2, 3, 2),
                Child = Nk.Row(3, Nk.Text(tag, Nk.FontCaption), close),
            });
        }
        if (tags.Count > 0) column.Children.Add(chips);
        TextBox? box = null;
        var field = Text(Nk.GlyphTag, "Add a tag and press Enter", "", _ => { }, id, "Tags", enter: () =>
        {
            if (box is null) return;
            var text = box.Text;
            box.Text = "";
            add(text);
        });
        box = FindTextBox(field);
        column.Children.Add(field);
        return column;
    }

    static TextBox? FindTextBox(DependencyObject root)
    {
        if (root is TextBox box) return box;
        switch (root)
        {
            case Panel panel:
                foreach (var child in panel.Children)
                    if (FindTextBox(child) is { } found) return found;
                break;
            case Border border when border.Child is not null:
                return FindTextBox(border.Child);
        }
        return null;
    }

    /// A switch with an icon and a title, and a line under it while it is on.
    public static FrameworkElement Toggle(string glyph, string title, bool on, Action<bool> changed, string id, string? detail = null)
    {
        var toggle = new ToggleSwitch { IsOn = on, OnContent = "", OffContent = "", MinWidth = 0 }.Id(id).Named(title);
        Accent(toggle);
        var row = Nk.Columns("auto,*,auto", Nk.Icon(glyph, 12, "NkTextTertiaryBrush"), Nk.Text(title), toggle);
        var column = Nk.Column(2, Frame(row));
        if (detail is not null && on) column.Children.Add(Nk.Caption(detail));
        toggle.Toggled += (_, _) => changed(toggle.IsOn);
        return column;
    }

    /// The accent teal on a switch, never the Windows accent colour.
    public static void Accent(ToggleSwitch toggle)
    {
        toggle.Resources["ToggleSwitchFillOn"] = Nk.B("NkAccentFillBrush");
        toggle.Resources["ToggleSwitchFillOnPointerOver"] = Nk.B("NkAccentFillHoverBrush");
        toggle.Resources["ToggleSwitchFillOnPressed"] = Nk.B("NkAccentFillHoverBrush");
        toggle.Resources["ToggleSwitchStrokeOn"] = Nk.B("NkAccentFillBrush");
        toggle.Resources["ToggleSwitchStrokeOnPointerOver"] = Nk.B("NkAccentFillHoverBrush");
    }

    public static CheckBox Check(string text, bool on, Action<bool> changed, string id, bool enabled = true)
    {
        var box = new CheckBox { Content = text, IsChecked = on, IsEnabled = enabled }.Id(id);
        box.Resources["CheckBoxCheckBackgroundFillChecked"] = Nk.B("NkAccentFillBrush");
        box.Resources["CheckBoxCheckBackgroundFillCheckedPointerOver"] = Nk.B("NkAccentFillHoverBrush");
        box.Resources["CheckBoxCheckBackgroundFillCheckedPressed"] = Nk.B("NkAccentFillHoverBrush");
        box.Resources["CheckBoxCheckBackgroundStrokeChecked"] = Nk.B("NkAccentFillBrush");
        box.Checked += (_, _) => changed(true);
        box.Unchecked += (_, _) => changed(false);
        return box;
    }

    /// "SSH on [22] port".
    public static FrameworkElement Port(string title, string placeholder, string text, Action<string> changed, string id, Func<string, bool> valid)
    {
        var box = Nk.BareTextBox(text, placeholder).Id(id).Named(title + " port");
        box.Width = 64;
        box.TextAlignment = TextAlignment.Center;
        var frame = Frame(box);
        frame.Padding = Nk.T(4, 0);
        void Mark() => frame.BorderBrush = Nk.B(valid(box.Text) ? "NkBorderInputBrush" : "NkAccentDangerBrush");
        box.TextChanged += (_, _) =>
        {
            Mark();
            changed(box.Text);
        };
        Mark();
        return Nk.Row(Nk.SpaceSm, Nk.Text(title), frame, Nk.Text("port"));
    }

    /// A name and a value on one line, as `NKDetailRow`.
    public static FrameworkElement Detail(string title, string value, bool mono = false) =>
        Nk.Columns("auto,*", Nk.Text(title, Nk.FontCaption, "NkTextSecondaryBrush"),
            Right(Nk.Text(value, Nk.FontCaption, "NkTextPrimaryBrush", wrap: true, mono: mono, select: true)));

    static TextBlock Right(TextBlock block)
    {
        block.TextAlignment = TextAlignment.Right;
        block.HorizontalAlignment = HorizontalAlignment.Right;
        return block;
    }

    static TextBlock Label(string title, bool visible)
    {
        var label = Nk.Text(title, Nk.FontMicro, "NkTextSecondaryBrush");
        label.Margin = Nk.T(2, 0, 0, 0);
        label.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        return label;
    }

    static FrameworkElement Labelled(TextBlock label, FrameworkElement field) => Nk.Column(2, label, field);

    static UIElement WithIcon(string? glyph, FrameworkElement content) =>
        glyph is null ? content : Nk.Columns("16,*", Nk.Icon(glyph, 12, "NkTextTertiaryBrush"), content);
}
