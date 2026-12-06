using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Sftp;

namespace NetKitty.App.Sftp;

/// The SFTP tab's questions, as ContentDialogs. Only one dialog can be open in a window, so
/// each waits its turn here.
static class SftpDialogs
{
    static readonly SemaphoreSlim One = new(1, 1);

    static async Task<ContentDialogResult> Show(ContentDialog dialog, XamlRoot root)
    {
        dialog.XamlRoot = root;
        dialog.RequestedTheme = (root.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default;
        if (dialog.DefaultButton == ContentDialogButton.None && !string.IsNullOrEmpty(dialog.PrimaryButtonText))
            dialog.DefaultButton = ContentDialogButton.Primary;
        await One.WaitAsync();
        try
        {
            return await dialog.ShowAsync();
        }
        finally
        {
            One.Release();
        }
    }

    static TextBlock Text(string text, string brush = "NkTextPrimaryBrush") => new()
    {
        Text = text,
        TextWrapping = TextWrapping.WrapWholeWords,
        IsTextSelectionEnabled = true,
        Foreground = global::NetKitty.App.Shell.ThemeBrushes.Get(brush),
    };

    public static async Task Alert(XamlRoot root, string message, string title = "Something went wrong")
    {
        await Show(new ContentDialog { Title = title, Content = Text(message), CloseButtonText = "OK", DefaultButton = ContentDialogButton.Close }, root);
    }

    public static async Task<bool> Confirm(XamlRoot root, string title, string detail, string action, bool destructive = true)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = Text(detail, "NkTextSecondaryBrush"),
            PrimaryButtonText = action,
            CloseButtonText = "Cancel",
        };
        AutomationProperties.SetAutomationId(dialog, "sftpConfirm");
        if (destructive)
        {
            dialog.PrimaryButtonStyle = DangerButtonStyle();
            dialog.DefaultButton = ContentDialogButton.Close;
        }
        return await Show(dialog, root) == ContentDialogResult.Primary;
    }

    static Style DangerButtonStyle()
    {
        var style = new Style(typeof(Button)) { BasedOn = (Style)Application.Current.Resources["DefaultButtonStyle"] };
        style.Setters.Add(new Setter(Control.ForegroundProperty, global::NetKitty.App.Shell.ThemeBrushes.Get("NkAccentDangerBrush")));
        return style;
    }

    /// New Folder and Rename. `problem` says why a name can't be used, live, as typed.
    public static async Task<string?> AskName(XamlRoot root, string title, string confirm, string initial,
        Func<string, string?> problem, string? current = null)
    {
        var box = new TextBox { Text = initial, PlaceholderText = "Name", MinWidth = 320 };
        AutomationProperties.SetAutomationId(box, "sftpName");
        var hint = Text("", "NkAccentDangerBrush");
        hint.FontSize = (double)Application.Current.Resources["NkFontCaption"];
        var panel = new StackPanel { Spacing = (double)Application.Current.Resources["NkSpaceSm"] };
        if (current is not null && current != initial) panel.Children.Add(Text("Current name: " + current, "NkTextSecondaryBrush"));
        panel.Children.Add(box);
        panel.Children.Add(hint);
        var dialog = new ContentDialog { Title = title, Content = panel, PrimaryButtonText = confirm, CloseButtonText = "Cancel" };
        void Check()
        {
            var why = box.Text.Length == 0 ? null : problem(box.Text);
            hint.Text = why ?? "";
            dialog.IsPrimaryButtonEnabled = box.Text.Trim().Length > 0 && why is null;
        }
        box.TextChanged += (_, _) => Check();
        box.Loaded += (_, _) =>
        {
            box.Focus(FocusState.Programmatic);
            // Select the name without its extension, as Explorer does on rename.
            var dot = box.Text.LastIndexOf('.');
            box.Select(0, dot > 0 ? dot : box.Text.Length);
        };
        Check();
        return await Show(dialog, root) == ContentDialogResult.Primary ? box.Text : null;
    }

    /// Owner, group and others: read, write, execute, as the Mac's Permissions sheet.
    public static async Task<uint?> AskPermissions(XamlRoot root, FileEntry entry)
    {
        var mode = (entry.Permissions ?? Convert.ToUInt32("644", 8)) & 0x1FF;
        var grid = new Grid { ColumnSpacing = 16, RowSpacing = 8 };
        for (var c = 0; c < 4; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (var r = 0; r < 4; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        string[] heads = ["", "Read", "Write", "Execute"];
        for (var c = 1; c < 4; c++)
        {
            var head = Text(heads[c], "NkTextSecondaryBrush");
            Grid.SetColumn(head, c);
            grid.Children.Add(head);
        }
        var summary = Text("", "NkTextSecondaryBrush");
        summary.FontFamily = (FontFamily)Application.Current.Resources["NkFontMono"];
        void Update() => summary.Text = $"{RemotePath.Octal(mode)}  {RemotePath.ModeString(mode)}";
        string[] who = ["Owner", "Group", "Others"];
        for (var r = 0; r < 3; r++)
        {
            var label = Text(who[r]);
            Grid.SetRow(label, r + 1);
            grid.Children.Add(label);
            var shift = 6 - 3 * r;
            for (var c = 0; c < 3; c++)
            {
                var bit = 4u >> c << shift;
                var box = new CheckBox { IsChecked = (mode & bit) != 0, MinWidth = 0 };
                AutomationProperties.SetAutomationId(box, $"perm{who[r]}{heads[c + 1]}");
                AutomationProperties.SetName(box, $"{who[r]} {heads[c + 1]}");
                box.Checked += (_, _) => { mode |= bit; Update(); };
                box.Unchecked += (_, _) => { mode &= ~bit; Update(); };
                Grid.SetRow(box, r + 1);
                Grid.SetColumn(box, c + 1);
                grid.Children.Add(box);
            }
        }
        Update();
        var panel = new StackPanel { Spacing = 14 };
        panel.Children.Add(grid);
        panel.Children.Add(summary);
        var dialog = new ContentDialog { Title = entry.DisplayName, Content = panel, PrimaryButtonText = "Apply", CloseButtonText = "Cancel" };
        AutomationProperties.SetAutomationId(dialog, "sftpPermissions");
        return await Show(dialog, root) == ContentDialogResult.Primary ? mode : null;
    }

    /// Names already taken where files are going: Replace, Keep Both, Skip, or Cancel.
    public static async Task<ConflictChoice?> AskConflict(XamlRoot root, IReadOnlyList<string> collisions, string title = "Replace existing items?")
    {
        ConflictChoice? choice = null;
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(Text(string.Join(", ", collisions.Select(name => UntrustedText.Visible(name))), "NkTextSecondaryBrush"));
        var dialog = new ContentDialog
        {
            Title = title,
            Content = panel,
            PrimaryButtonText = "Replace",
            SecondaryButtonText = "Keep Both",
            CloseButtonText = "Cancel",
            PrimaryButtonStyle = DangerButtonStyle(),
        };
        var skip = new HyperlinkButton { Content = "Skip these and copy the rest" };
        AutomationProperties.SetAutomationId(skip, "conflictSkip");
        skip.Click += (_, _) =>
        {
            choice = ConflictChoice.Skip;
            dialog.Hide();
        };
        panel.Children.Add(skip);
        AutomationProperties.SetAutomationId(dialog, "sftpConflict");
        var result = await Show(dialog, root);
        return result switch
        {
            ContentDialogResult.Primary => ConflictChoice.Replace,
            ContentDialogResult.Secondary => ConflictChoice.KeepBoth,
            _ => choice,
        };
    }

    /// A host seen for the first time: its key, to trust or not.
    public static async Task<bool> AskHostKey(XamlRoot root, PresentedHostKey key)
    {
        var place = key.Port == 22 ? key.Host : $"{key.Host}:{key.Port}";
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Text($"NetKitty has not connected to {UntrustedText.Visible(place)} before. Check that this fingerprint is the server’s before you trust it.", "NkTextSecondaryBrush"));
        var print = Text($"{key.Algorithm}\n{key.FingerprintSha256}");
        print.FontFamily = (FontFamily)Application.Current.Resources["NkFontMono"];
        panel.Children.Add(print);
        if (key.JumpIndex is { } hop) panel.Children.Add(Text($"This is jump host {hop + 1} on the way.", "NkTextSecondaryBrush"));
        var dialog = new ContentDialog { Title = "Trust this host?", Content = panel, PrimaryButtonText = "Trust and Connect", CloseButtonText = "Cancel" };
        AutomationProperties.SetAutomationId(dialog, "sftpHostKey");
        return await Show(dialog, root) == ContentDialogResult.Primary;
    }

    /// A password, or the server's questions. Answers go straight back to the core.
    public static async Task<string[]?> AskAuth(XamlRoot root, AuthPromptRequest request)
    {
        var panel = new StackPanel { Spacing = 8 };
        var who = request.Port == 22 ? request.Host : $"{request.Host}:{request.Port}";
        panel.Children.Add(Text($"{UntrustedText.Visible(request.Username)}@{UntrustedText.Visible(who)}", "NkTextSecondaryBrush"));
        if (request.Instructions.Length > 0) panel.Children.Add(Text(UntrustedText.Cleaned(request.Instructions, 1000)));
        var readers = new List<Func<string>>();
        var index = 0;
        foreach (var field in request.Fields.Length > 0 ? request.Fields : [new AuthPromptField("Password", false)])
        {
            var label = UntrustedText.SingleLine(field.Text, 200);
            if (field.Echo)
            {
                var box = new TextBox { Header = label };
                AutomationProperties.SetAutomationId(box, $"authField{index}");
                panel.Children.Add(box);
                readers.Add(() => box.Text);
            }
            else
            {
                var box = new PasswordBox { Header = label };
                AutomationProperties.SetAutomationId(box, $"authField{index}");
                panel.Children.Add(box);
                readers.Add(() => box.Password);
            }
            index++;
        }
        var title = request.Name.Length > 0 ? UntrustedText.SingleLine(request.Name, 100) : "Sign in";
        var dialog = new ContentDialog { Title = title, Content = panel, PrimaryButtonText = "Sign In", CloseButtonText = "Cancel" };
        AutomationProperties.SetAutomationId(dialog, "sftpAuth");
        return await Show(dialog, root) == ContentDialogResult.Primary ? readers.Select(read => read()).ToArray() : null;
    }
}
