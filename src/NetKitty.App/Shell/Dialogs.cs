using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace NetKitty.App.Shell;

/// Small questions as ContentDialogs. Windows allows one open at a time, so they wait for
/// each other.
public static class Dialogs
{
    static readonly SemaphoreSlim one = new(1, 1);

    static async Task<ContentDialogResult> Show(ContentDialog dialog)
    {
        await one.WaitAsync();
        try
        {
            dialog.RequestedTheme = ThemeManager.Theme;
            return await dialog.ShowAsync();
        }
        finally
        {
            one.Release();
        }
    }

    /// True when the user chose `confirm`.
    public static async Task<bool> Confirm(XamlRoot root, string title, string message, string confirm,
        string cancel = "Cancel", bool destructive = true)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = confirm,
            CloseButtonText = cancel,
            DefaultButton = destructive ? ContentDialogButton.Close : ContentDialogButton.Primary,
        };
        AutomationProperties.SetAutomationId(dialog, "confirmDialog");
        return await Show(dialog) == ContentDialogResult.Primary;
    }

    /// A line of text, or null when cancelled.
    public static async Task<string?> AskText(XamlRoot root, string title, string placeholder, string text, string confirm)
    {
        var box = new TextBox { Text = text, PlaceholderText = placeholder, SelectionStart = 0, SelectionLength = text.Length };
        AutomationProperties.SetAutomationId(box, "dialogText");
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = box,
            PrimaryButtonText = confirm,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);
        return await Show(dialog) == ContentDialogResult.Primary ? box.Text : null;
    }

    public static async Task Inform(XamlRoot root, string title, string message)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
            CloseButtonText = "OK",
        };
        await Show(dialog);
    }
}
