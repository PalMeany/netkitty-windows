using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NetKitty.Core.Ffi;
using NetKitty.Logic.App;
using Windows.ApplicationModel.DataTransfer;

namespace NetKitty.App.Shell;

/// Small builders for the forms in sheets and Settings, on the shared styles. Code rather
/// than XAML because each flow's step picks its own fields.
public static class Form
{
    public static Style Style(string key) => (Style)Application.Current.Resources[key];
    public static Brush Brush(string key) => global::NetKitty.App.Shell.ThemeBrushes.Get(key);

    public static TextBlock Title(string text) => new()
    {
        Text = text, Style = Style("NkTitleTextStyle"), FontSize = 17, TextWrapping = TextWrapping.Wrap,
    };

    public static TextBlock Header(string text) => new()
    {
        Text = text, Style = Style("NkBodyStrongTextStyle"), TextWrapping = TextWrapping.Wrap,
    };

    public static TextBlock Text(string text) => new()
    {
        Text = text, Style = Style("NkBodyTextStyle"), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None,
    };

    public static TextBlock Note(string text) => new() { Text = text, Style = Style("NkCaptionTextStyle") };

    public static TextBox Field(string placeholder, string value, Action<string> set, string id)
    {
        var box = new TextBox { PlaceholderText = placeholder, Text = value, IsSpellCheckEnabled = false };
        box.TextChanged += (_, _) => set(box.Text);
        AutomationProperties.SetAutomationId(box, id);
        AutomationProperties.SetName(box, placeholder);
        return box;
    }

    public static PasswordBox Secret(string placeholder, string value, Action<string> set, string id)
    {
        var box = new PasswordBox { PlaceholderText = placeholder, Password = value };
        box.PasswordChanged += (_, _) => set(box.Password);
        AutomationProperties.SetAutomationId(box, id);
        AutomationProperties.SetName(box, placeholder);
        return box;
    }

    public static CheckBox Check(string text, bool value, Action<bool> set, string id)
    {
        var box = new CheckBox { Content = text, IsChecked = value };
        box.Checked += (_, _) => set(true);
        box.Unchecked += (_, _) => set(false);
        AutomationProperties.SetAutomationId(box, id);
        return box;
    }

    public static Button Button(string text, Action run, string id, string style = "NkSecondaryButtonStyle")
    {
        var button = new Button { Content = text, Style = Style(style) };
        button.Click += (_, _) => run();
        AutomationProperties.SetAutomationId(button, id);
        return button;
    }

    public static Button Primary(string text, Action run, string id = "sheetConfirm") => Button(text, run, id, "NkPrimaryButtonStyle");

    public static StackPanel Stack(double spacing = 12, params UIElement[] children)
    {
        var stack = new StackPanel { Spacing = spacing };
        foreach (var child in children) stack.Children.Add(child);
        return stack;
    }

    public static StackPanel Row(double spacing = 8, params UIElement[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing };
        foreach (var child in children) row.Children.Add(child);
        return row;
    }

    /// The two account security modes, with what each one means.
    public static StackPanel SecurityPicker(AccountSecurity? value, Action<AccountSecurity> set)
    {
        var panel = new StackPanel { Spacing = 10 };
        AutomationProperties.SetAutomationId(panel, "securityMode");
        foreach (var (mode, title, text, id) in new[]
        {
            (AccountSecurity.Password, CredentialTexts.PasswordOnlyTitle, CredentialTexts.PasswordOnlyText, "securityPassword"),
            (AccountSecurity.PasswordAndSecretKey, CredentialTexts.SecretKeyTitle, CredentialTexts.SecretKeyText, "securitySecretKey"),
        })
        {
            var radio = new RadioButton
            {
                GroupName = "security", IsChecked = value == mode,
                Content = Stack(2, new TextBlock { Text = title, Style = Style("NkBodyTextStyle") }, Note(text)),
            };
            radio.Checked += (_, _) => set(mode);
            AutomationProperties.SetAutomationId(radio, id);
            panel.Children.Add(radio);
        }
        return panel;
    }

    /// A secret shown once, in the mono font, with Copy.
    public static FrameworkElement SecretRow(string title, string value, string id)
    {
        var text = new TextBlock
        {
            Text = value, Style = Style("NkMonoTextStyle"), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None,
        };
        AutomationProperties.SetAutomationId(text, id);
        var copy = Button("Copy", () => CopySecret(value), id + "Copy");
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(copy, 1);
        grid.Children.Add(text);
        grid.Children.Add(copy);
        return Stack(6, Header(title), grid);
    }

    /// Copies a secret so that clipboard history and cloud clipboard leave it out.
    public static void CopySecret(string value)
    {
        var package = new DataPackage();
        package.SetText(value);
        // Clipboard managers that honour it skip this content.
        package.Properties.Add("ExcludeClipboardContentFromMonitorProcessing", new byte[] { 0 });
        Clipboard.SetContentWithOptions(package, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });
    }

    /// The error line at the foot of a form. A rate limit means "not yet", so it is quiet.
    public static TextBlock Error(string id = "formError")
    {
        var text = new TextBlock { Style = Style("NkErrorTextStyle"), Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(text, id);
        return text;
    }

    public static void SetError(TextBlock line, string? message)
    {
        line.Text = message ?? "";
        line.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        line.Foreground = message is not null && RateLimit.IsMessage(message) ? Brush("NkTextSecondaryBrush") : Brush("NkAccentDangerBrush");
    }
}
