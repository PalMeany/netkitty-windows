using System.Diagnostics;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NetKitty.Logic.AI;
using NetKitty.Logic.Terminal;

namespace NetKitty.App.Terminal;

/// Settings → Terminal, as the Mac's Terminal pane: terminal behaviour, cursor, font,
/// theme, autocomplete and session logs. `Section = Ai` shows Settings → AI instead. The
/// shell's Settings window hosts it; every change is saved at once.
public sealed partial class TerminalSettingsView : UserControl
{
    public enum Part { Terminal, Ai }

    readonly TerminalHub hub;
    readonly Part part;
    AISettingsModel? ai;

    public TerminalSettingsView() : this(Part.Terminal) { }

    public TerminalSettingsView(Part part)
    {
        hub = App.Model.Terminal;
        this.part = part;
        InitializeComponent();
        Loaded += (_, _) => Build();
        Unloaded += (_, _) => { ai?.Dispose(); ai = null; };
    }

    TerminalSettings Settings => hub.Settings;

    Brush Res(string key) => (Brush)Application.Current.Resources[key];

    void Build()
    {
        Cards.Children.Clear();
        if (part == Part.Ai)
        {
            BuildAI();
            return;
        }

        var terminal = Card("Terminal settings");
        Row(terminal, "Autoreconnect", "When a connection drops, try again after 1, 2, 5, 10 and 30 seconds.",
            Switch(Settings.AutoReconnect, "autoReconnect", v => Settings.AutoReconnect = v));
        Row(terminal, "Select text to copy", "Copies a selection when the mouse button is released.",
            Switch(Settings.SelectToCopy, "selectToCopy", v => Settings.SelectToCopy = v));
        Row(terminal, "Right click", "As in Windows Terminal: copy the selection, or paste when nothing is selected.",
            Choice([("Copy or paste", RightClickAction.CopyOrPaste), ("Paste", RightClickAction.Paste), ("Show a menu", RightClickAction.Menu)],
                Settings.RightClick, "rightClick", v => Settings.RightClick = v));
        Row(terminal, "App shortcuts in the terminal",
            "Ctrl+Shift+letter leaves Ctrl+W, Ctrl+B, Ctrl+D and the rest to the shell, as Windows Terminal does. Ctrl+letter works as Command does on a Mac. Ctrl+C always goes to the shell.",
            Choice([("Ctrl+Shift+letter", TerminalAppKeys.CtrlShift), ("Ctrl+letter", TerminalAppKeys.Ctrl)],
                Settings.AppKeys, "appKeys", v => Settings.AppKeys = v));
        Row(terminal, "Bell", "A tab in the background shows a bell when it rings.",
            Choice([("None", BellMode.None), ("Sound", BellMode.Sound), ("Flash", BellMode.Visual)], Settings.Bell, "bell", v => Settings.Bell = v));
        Row(terminal, "Use bright colors for bold text", null,
            Switch(Settings.BoldIsBright, "boldIsBright", v => Settings.BoldIsBright = v));
        Row(terminal, "Terminal emulation type", "For new connections.",
            Choice(TerminalSettings.TerminalTypes.Select(t => (t, t)).ToList(), Settings.TerminalType, "terminalType", v => Settings.TerminalType = v));
        Row(terminal, "Scrollback", null,
            Choice(TerminalSettings.ScrollbackChoices.Select(n => ($"{n:N0} lines", n)).ToList(), Settings.Scrollback, "scrollback", v => Settings.Scrollback = v));

        var cursor = Card("Cursor");
        Row(cursor, "Style", null,
            Choice([("Block", CursorShape.Block), ("Underline", CursorShape.Underline), ("Bar", CursorShape.Bar)],
                Settings.CursorShape, "cursorShape", v => Settings.CursorShape = v));
        Row(cursor, "Blink", null, Switch(Settings.CursorBlink, "cursorBlink", v => Settings.CursorBlink = v));

        var font = Card("Font", "Source Code Pro comes with NetKitty, under the SIL Open Font License 1.1.");
        Row(font, "Font", null,
            Choice(TerminalSettings.FontChoices.Select(f => (TerminalSettings.FontTitle(f), f)).ToList(), Settings.FontName, "fontFamily", v => Settings.FontName = v));
        var size = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var value = new TextBlock { Text = ((int)Settings.FontSize).ToString(), VerticalAlignment = VerticalAlignment.Center, MinWidth = 24, TextAlignment = TextAlignment.Center };
        size.Children.Add(Small("", "Smaller text", "fontSmaller", () => { Settings.DecreaseFont(); value.Text = ((int)Settings.FontSize).ToString(); }));
        size.Children.Add(value);
        size.Children.Add(Small("", "Bigger text", "fontBigger", () => { Settings.IncreaseFont(); value.Text = ((int)Settings.FontSize).ToString(); }));
        Row(font, "Text Size", null, size);

        var theme = Card("Theme", "The tab bar and side panel take this theme’s colors in a terminal tab. Change it live from a terminal’s side panel (Ctrl+Shift+.).");
        var themes = new List<(string, string)> { ("Match System", TerminalTheme.SystemId) };
        themes.AddRange(TerminalTheme.Catalog.Select(t => (t.Name, t.Id)));
        Row(theme, "Theme", null, Choice(themes, Settings.ThemeId, "terminalTheme", v => { Settings.ThemeId = v; hub.ThemeChanged(); }));

        var auto = Card("Autocomplete",
            "Suggestions come from what you ran in this tab, the server’s shell history and the files in the folder you are typing. " +
            "What you type is read back from the screen, so a password typed at a silent prompt is never seen.");
        Row(auto, "Suggest commands and paths", "Shows suggestions under the cursor at a shell prompt. Tab or → accepts, Esc closes.",
            Switch(hub.Autocomplete.Enabled, "autocompleteEnabled", v => hub.Autocomplete.Enabled = v));
        Row(auto, "Use the server’s shell history", "Reads ~/.bash_history and ~/.zsh_history from a host once, over SFTP, and keeps them in memory until NetKitty locks.",
            Switch(hub.Autocomplete.UseServerHistory, "autocompleteServerHistory", v => hub.Autocomplete.UseServerHistory = v));
        Row(auto, "Ask AI too", "After a pause in typing, asks the model in Settings → AI. Needs a key there.",
            Switch(hub.Autocomplete.UseAI, "autocompleteAI", v => hub.Autocomplete.UseAI = v));

        var logs = Card("Session logs", "Only what the server sends is saved, never what you type. Commands the shell echoes back are part of that output, so they are saved too.");
        Row(logs, "Log session output to file", "For every host. A host can turn it on or off for itself under Show more.",
            Switch(hub.SessionLogs.LogByDefault, "sessionLogByDefault", v => hub.SessionLogs.LogByDefault = v));
        Row(logs, "Save as plain text", "Leaves out colors and control codes.",
            Switch(hub.SessionLogs.PlainText, "sessionLogPlainText", v => hub.SessionLogs.PlainText = v));
        var folderText = new TextBlock { Text = hub.SessionLogs.Folder, TextWrapping = TextWrapping.Wrap, Foreground = Res("NkTextSecondaryBrush"), IsTextSelectionEnabled = true };
        var folderButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        folderButtons.Children.Add(Button("Choose…", "sessionLogChoose", async () =>
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
            picker.FileTypeFilter.Add("*");
            if (App.MainWindow is { } window)
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
            if (await picker.PickSingleFolderAsync() is { } folder)
            {
                hub.SessionLogs.FolderPath = folder.Path;
                folderText.Text = hub.SessionLogs.Folder;
            }
        }));
        folderButtons.Children.Add(Button("Show", "sessionLogShow", () =>
        {
            Directory.CreateDirectory(hub.SessionLogs.Folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{hub.SessionLogs.Folder}\"") { UseShellExecute = false });
            return Task.CompletedTask;
        }));
        var folder = new StackPanel { Spacing = 6 };
        folder.Children.Add(new TextBlock { Text = "Folder", FontWeight = FontWeights.Medium });
        folder.Children.Add(folderText);
        folder.Children.Add(folderButtons);
        Add(logs, folder);
    }

    void BuildAI()
    {
        ai = new AISettingsModel(hub.AI);
        var card = Card("AI", AISettingsModel.Footer);
        var endpoint = new TextBox { Header = "Endpoint", Text = hub.AI.Endpoint, PlaceholderText = AIEndpoint.DefaultUrl, IsSpellCheckEnabled = false };
        AutomationProperties.SetAutomationId(endpoint, "aiEndpoint");
        var endpointError = new TextBlock { Foreground = Res("NkAccentDangerBrush"), TextWrapping = TextWrapping.Wrap };
        endpoint.TextChanged += (_, _) => { hub.AI.Endpoint = endpoint.Text; endpointError.Text = hub.AI.EndpointError ?? ""; };
        Add(card, endpoint);
        Add(card, new TextBlock { Text = AISettingsModel.EndpointHelp, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Res("NkTextSecondaryBrush") });
        Add(card, endpointError);
        var model = new TextBox { Header = "Model", Text = hub.AI.Model, PlaceholderText = AIAssistant.DefaultModel, IsSpellCheckEnabled = false };
        AutomationProperties.SetAutomationId(model, "aiModel");
        model.TextChanged += (_, _) => hub.AI.Model = model.Text;
        Add(card, model);
        var key = new PasswordBox { Header = "API key", PlaceholderText = ai.KeyPrompt };
        AutomationProperties.SetAutomationId(key, "aiKey");
        key.PasswordChanged += (_, _) => ai.KeyText = key.Password;
        Add(card, key);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(status, "aiStatus");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(Button("Save Key", "aiSaveKey", async () => { await ai.SaveKeyCommand.ExecuteAsync(null); key.Password = ""; key.PlaceholderText = ai.KeyPrompt; }));
        buttons.Children.Add(Button("Remove Key", "aiRemoveKey", async () => { await ai.RemoveKeyCommand.ExecuteAsync(null); key.PlaceholderText = ai.KeyPrompt; }));
        buttons.Children.Add(Button("Test", "aiTest", () => ai.TestCommand.ExecuteAsync(null)));
        Add(card, buttons);
        Add(card, status);
        ai.PropertyChanged += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (ai is null) return;
            status.Text = ai.IsWorking ? "Working…" : ai.Status ?? "";
            status.Foreground = Res(ai.StatusIsError ? "NkAccentDangerBrush" : "NkAccentPrimaryBrush");
        });
    }

    // ---- Pieces ----

    StackPanel Card(string title, string? footer = null)
    {
        var body = new StackPanel { Spacing = 14 };
        body.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold });
        var border = new Border
        {
            Child = body, Padding = new Thickness(20), CornerRadius = new CornerRadius(12),
            Background = Res("NkBgSurfaceBrush"), BorderBrush = Res("NkBorderSubtleBrush"), BorderThickness = new Thickness(1),
        };
        AutomationProperties.SetName(border, title);
        Cards.Children.Add(border);
        // The footer stays last: rows go in above it.
        if (footer is not null)
            body.Children.Add(new TextBlock { Text = footer, Tag = "footer", TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Res("NkTextSecondaryBrush") });
        return body;
    }

    static void Add(StackPanel card, UIElement element)
    {
        var last = card.Children.Count > 0 ? card.Children[^1] as FrameworkElement : null;
        if (last?.Tag as string == "footer") card.Children.Insert(card.Children.Count - 1, element);
        else card.Children.Add(element);
    }

    void Row(StackPanel card, string title, string? detail, FrameworkElement control)
    {
        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.Medium, TextWrapping = TextWrapping.Wrap });
        if (detail is not null) text.Children.Add(new TextBlock { Text = detail, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Res("NkTextSecondaryBrush") });
        grid.Children.Add(text);
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        AutomationProperties.SetName(control, title);
        Add(card, grid);
    }

    static ToggleSwitch Switch(bool value, string id, Action<bool> changed)
    {
        var toggle = new ToggleSwitch { IsOn = value, OnContent = "", OffContent = "", MinWidth = 0 };
        AutomationProperties.SetAutomationId(toggle, id);
        toggle.Toggled += (_, _) => changed(toggle.IsOn);
        return toggle;
    }

    static ComboBox Choice<T>(IReadOnlyList<(string Title, T Value)> options, T current, string id, Action<T> changed)
    {
        var box = new ComboBox { MinWidth = 180 };
        foreach (var (title, _) in options) box.Items.Add(title);
        var index = options.ToList().FindIndex(o => EqualityComparer<T>.Default.Equals(o.Value, current));
        box.SelectedIndex = Math.Max(0, index);
        AutomationProperties.SetAutomationId(box, id);
        box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) changed(options[box.SelectedIndex].Value); };
        return box;
    }

    static Button Button(string text, string id, Func<Task> click)
    {
        var button = new Button { Content = text };
        AutomationProperties.SetAutomationId(button, id);
        button.Click += async (_, _) => await click();
        return button;
    }

    static Button Small(string glyph, string tip, string id, Action click)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 12 }, Padding = new Thickness(8, 6, 8, 6), MinHeight = 0 };
        ToolTipService.SetToolTip(button, tip);
        AutomationProperties.SetName(button, tip);
        AutomationProperties.SetAutomationId(button, id);
        button.Click += (_, _) => click();
        return button;
    }
}
