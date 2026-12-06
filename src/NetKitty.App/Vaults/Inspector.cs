using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NetKitty.Logic.Vault;

namespace NetKitty.App.Vaults;

/// The right-hand panel: what shows in it, and closing it. Every section opens its inspector
/// here; it moves the content over rather than covering it.
interface IInspectorHost
{
    /// Shows a panel. `key` names what it shows, so a card can tell it is open. The editor, if
    /// any, saves what is pending when the panel closes or another opens.
    void Open(string key, FrameworkElement panel, ItemEditor? editor = null);
    void Close();
    string? OpenKey { get; }
    XamlRoot? Root { get; }
}

/// The inspector frame: a title row with ⋯ and close, scrolling sections, and a pinned button
/// at the foot, as `InspectorPanel`.
sealed class InspectorPanel : Grid
{
    readonly StackPanel body = Nk.Column(Nk.SpaceMd);
    readonly Border footer = new() { Padding = Nk.T(Nk.SpaceLg) };
    readonly TextBlock title;
    readonly Button more;

    public InspectorPanel(string titleText, Action onClose, MenuFlyout? menu = null)
    {
        Width = Nk.InspectorWidth;
        Background = Nk.B("NkBgAppBrush");
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(52) });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1) });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        title = Nk.Text(titleText, Nk.FontTitle, semibold: true);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        more = Nk.IconButton(Nk.GlyphMore, "More", () => { }, "inspectorMore", "NkTextPrimaryBrush");
        more.Flyout = menu;
        more.Visibility = menu is null ? Visibility.Collapsed : Visibility.Visible;
        var close = Nk.IconButton(Nk.GlyphClosePane, "Close", onClose, "closeInspector", "NkTextPrimaryBrush");
        close.KeyboardAccelerators.Add(new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape });
        var header = Nk.Columns("*,auto,auto", title, more, close);
        header.Padding = Nk.T(Nk.SpaceLg, 0);
        header.ColumnSpacing = Nk.SpaceXs;
        Children.Add(header);

        var line = Nk.Divider();
        SetRow(line, 1);
        Children.Add(line);

        body.Padding = Nk.T(Nk.SpaceLg);
        var scroll = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        SetRow(scroll, 2);
        Children.Add(scroll);

        var foot = Nk.Column(0, Nk.Divider(), footer);
        SetRow(foot, 3);
        Children.Add(foot);
        footer.Visibility = Visibility.Collapsed;
        this.Id("inspector");
    }

    public string Title
    {
        set => title.Text = value;
    }

    public void SetMenu(MenuFlyout? menu)
    {
        more.Flyout = menu;
        more.Visibility = menu is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// Replaces what is in the panel.
    public void SetContent(params UIElement?[] sections)
    {
        body.Children.Clear();
        foreach (var section in sections)
            if (section is not null) body.Children.Add(section);
    }

    /// What a newer NetKitty wrote, or a read-only team vault holds: shown, not editable.
    public void SetReadOnly(bool locked)
    {
        body.IsHitTestVisible = !locked;
        body.Opacity = locked ? 0.7 : 1;
    }

    public void SetFooter(UIElement? content)
    {
        footer.Child = content;
        footer.Visibility = content is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// A rounded card holding a group of fields, as `InspectorSection`.
    public static Border Section(string? title, params UIElement?[] children)
    {
        var column = Nk.Column(Nk.SpaceSm);
        if (title is not null)
        {
            var heading = Nk.Text(title, Nk.FontBody);
            heading.FontWeight = FontWeights.Medium;
            column.Children.Add(heading);
        }
        foreach (var child in children)
            if (child is not null) column.Children.Add(child);
        return new Border
        {
            Background = Nk.B("NkBgSurfaceBrush"),
            CornerRadius = new CornerRadius(Nk.RadiusLg),
            Padding = Nk.T(Nk.SpaceMd),
            Child = column,
        };
    }
}

/// Confirmations and small dialogs, with the accent teal on their main button.
static class Dialogs
{
    public static ContentDialog Make(XamlRoot? root, string title, object content, string? primary, string close = "Cancel", bool danger = false)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = content,
            PrimaryButtonText = primary ?? "",
            CloseButtonText = close,
            DefaultButton = primary is null ? ContentDialogButton.Close : ContentDialogButton.Primary,
            RequestedTheme = Nk.Theme,
        };
        var fill = danger ? "NkAccentDangerBrush" : "NkAccentFillBrush";
        dialog.Resources["AccentButtonBackground"] = Nk.B(fill);
        dialog.Resources["AccentButtonBackgroundPointerOver"] = Nk.B(danger ? "NkAccentDangerBrush" : "NkAccentFillHoverBrush");
        dialog.Resources["AccentButtonBackgroundPressed"] = Nk.B(fill);
        dialog.Resources["AccentButtonForeground"] = Nk.B("NkTextOnAccentBrush");
        dialog.Resources["AccentButtonForegroundPointerOver"] = Nk.B("NkTextOnAccentBrush");
        dialog.Resources["AccentButtonForegroundPressed"] = Nk.B("NkTextOnAccentBrush");
        return dialog;
    }

    /// "Delete this host?" with what it means. True when confirmed.
    public static async Task<bool> Confirm(XamlRoot? root, string title, string message, string action, bool danger = true)
    {
        if (root is null) return false;
        var dialog = Make(root, title, Nk.Text(message, wrap: true), action, danger: danger);
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    public static async Task Inform(XamlRoot? root, string title, string message)
    {
        if (root is null) return;
        await Make(root, title, Nk.Text(message, wrap: true), null, "OK").ShowAsync();
    }
}

/// The open dialog for files the user picks. Only the file chosen is read.
static class FilePicker
{
    /// Asks for a file and reads it as text, refusing anything larger than `limit`. Null when the
    /// user cancelled.
    public static async Task<(string Name, string Text)?> ChooseText(XamlRoot? root, long limit, params string[] extensions)
    {
        if (await ChooseFile(root, extensions) is not { } file) return null;
        return (Path.GetFileName(file), await ChosenFile.ReadText(file, limit));
    }

    /// Asks for a file. Null when the user cancelled.
    public static async Task<string?> ChooseFile(XamlRoot? root, params string[] extensions)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        if (extensions.Length == 0) picker.FileTypeFilter.Add("*");
        foreach (var extension in extensions) picker.FileTypeFilter.Add(extension.StartsWith('.') ? extension : "." + extension);
        if (extensions.Length > 0) picker.FileTypeFilter.Add("*");
        var windowId = root?.ContentIslandEnvironment?.AppWindowId;
        if (windowId is { } id)
            WinRT.Interop.InitializeWithWindow.Initialize(picker, Microsoft.UI.Win32Interop.GetWindowFromWindowId(id));
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }
}
