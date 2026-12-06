using System.ComponentModel;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Terminal;
using Windows.System;

namespace NetKitty.App.Terminal;

/// The side panel of terminal tabs: Search, Snippets, History, Ask AI and Appearance, in
/// the active terminal's chrome colours. Thin: the state is `TerminalSidePanel`.
public sealed partial class TerminalSidePanelView : UserControl
{
    readonly TerminalHub hub;
    TerminalSidePanel Panel => hub.Panel;
    TerminalChrome chrome = TerminalChrome.Derive(TerminalTheme.System(true));
    TerminalPanelPage? drawn;
    SnippetRecord? editing;
    TextBox? searchBox;
    StackPanel? historyList;

    static readonly (TerminalPanelPage Page, string Glyph, string Title, string Id)[] Pages =
    [
        (TerminalPanelPage.Search, "", "Search", "panelSearch"),
        (TerminalPanelPage.Snippets, "", "Snippets", "panelSnippets"),
        (TerminalPanelPage.History, "", "History", "panelHistory"),
        (TerminalPanelPage.Ai, "", "Ask AI", "panelAI"),
        (TerminalPanelPage.Appearance, "", "Appearance", "panelAppearance"),
    ];

    public TerminalSidePanelView(TerminalHub hub)
    {
        this.hub = hub;
        InitializeComponent();
        Loaded += (_, _) =>
        {
            Panel.PropertyChanged += PanelChanged;
            hub.Settings.PropertyChanged += SettingsChanged;
            hub.Sent.PropertyChanged += HistoryChanged;
            hub.HostHistory.PropertyChanged += HistoryChanged;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            Panel.PropertyChanged -= PanelChanged;
            hub.Settings.PropertyChanged -= SettingsChanged;
            hub.Sent.PropertyChanged -= HistoryChanged;
            hub.HostHistory.PropertyChanged -= HistoryChanged;
        };
    }

    void PanelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TerminalSidePanel.Page):
            case nameof(TerminalSidePanel.ThemedHost):
            case nameof(TerminalSidePanel.SelectedThemeId):
            case nameof(TerminalSidePanel.FontExpanded):
                drawn = null;
                Refresh();
                break;
            case nameof(TerminalSidePanel.SearchSummary):
                if (searchSummary is not null) searchSummary.Text = Panel.SearchSummary;
                break;
            case nameof(TerminalSidePanel.SearchFocusRequest):
                FocusSearch();
                break;
            case nameof(TerminalSidePanel.CanSend):
            case nameof(TerminalSidePanel.ServerState):
                if (Panel.Page == TerminalPanelPage.History) FillHistory();
                break;
        }
    }

    void SettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (Panel.Page == TerminalPanelPage.Appearance || e.PropertyName == nameof(TerminalSettings.ThemeId))
        {
            drawn = null;
            Refresh();
        }
    }

    void HistoryChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (Panel.Page == TerminalPanelPage.History) DispatcherQueue.TryEnqueue(FillHistory);
    }

    SolidColorBrush Solid(uint rgb) => new(Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    public void Refresh()
    {
        var pane = hub.ActivePane;
        chrome = TerminalChrome.Derive(pane is null ? hub.Settings.Theme(ActualTheme == ElementTheme.Dark) : hub.Theme(pane, ActualTheme == ElementTheme.Dark));
        Frame.Background = Solid(chrome.Background);
        Frame.BorderBrush = Solid(chrome.Surface);
        DrawPageButtons();
        RecordButton.IsChecked = pane?.IsRecording == true;
        RecordButton.IsEnabled = pane is not null;
        RecordIcon.Foreground = Solid(pane?.IsRecording == true ? 0xE5484Du : chrome.SecondaryText);
        ToolTipService.SetToolTip(RecordButton, pane?.IsRecording == true
            ? $"Stop recording output{(pane.RecordingFile is { } file ? $" ({Path.GetFileName(file)})" : "")}"
            : "Start recording output to a session log");
        var page = Panel.Page ?? TerminalPanelPage.Snippets;
        if (drawn == page && page != TerminalPanelPage.History) return;
        drawn = page;
        PageHost.Content = page switch
        {
            TerminalPanelPage.Search => SearchPage(),
            TerminalPanelPage.Snippets => editing is not null ? SnippetEditor(editing) : SnippetsPage(),
            TerminalPanelPage.History => HistoryPage(),
            TerminalPanelPage.Ai => AIPage(),
            _ => AppearancePage(),
        };
    }

    void DrawPageButtons()
    {
        PageButtons.Children.Clear();
        foreach (var (page, glyph, title, id) in Pages)
        {
            var selected = (Panel.Page ?? TerminalPanelPage.Snippets) == page;
            var button = new Button
            {
                Content = new FontIcon { Glyph = glyph, FontSize = 16, Foreground = Solid(selected ? chrome.Text : chrome.SecondaryText) },
                Padding = new Thickness(8, 6, 8, 6),
                MinHeight = 0,
                BorderThickness = new Thickness(0),
                Background = selected ? Solid(chrome.Selected) : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            };
            ToolTipService.SetToolTip(button, title);
            AutomationProperties.SetName(button, title);
            AutomationProperties.SetAutomationId(button, id);
            button.Click += (_, _) => { editing = null; Panel.Show(page); };
            PageButtons.Children.Add(button);
        }
    }

    void OnRecord(object sender, RoutedEventArgs e)
    {
        if (hub.ActivePane is { } pane) hub.ToggleRecording(pane);
        Refresh();
    }

    // ---- Shared pieces ----

    TextBlock Label(string text, double size = 14, bool secondary = false, bool bold = false) => new()
    {
        Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap,
        Foreground = Solid(secondary ? chrome.SecondaryText : chrome.Text),
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
    };

    TextBox Field(string placeholder, string text, string id, Action<string> changed)
    {
        var box = new TextBox { PlaceholderText = placeholder, Text = text, IsSpellCheckEnabled = false };
        AutomationProperties.SetAutomationId(box, id);
        box.TextChanged += (_, _) => changed(box.Text);
        return box;
    }

    UIElement Empty(string glyph, string title, string message)
    {
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 24, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(new Border
        {
            Width = 44, Height = 44, CornerRadius = new CornerRadius(10), Background = Solid(chrome.Surface), HorizontalAlignment = HorizontalAlignment.Center,
            Child = new FontIcon { Glyph = glyph, FontSize = 18, Foreground = Solid(chrome.SecondaryText) },
        });
        var heading = Label(title, 14, bold: true);
        heading.HorizontalAlignment = HorizontalAlignment.Center;
        heading.TextAlignment = TextAlignment.Center;
        panel.Children.Add(heading);
        if (message.Length > 0)
        {
            var text = Label(message, 13, secondary: true);
            text.TextAlignment = TextAlignment.Center;
            panel.Children.Add(text);
        }
        return panel;
    }

    static Button Chip(string text, string id, bool accent, Action click)
    {
        var button = new Button { Content = text, Padding = new Thickness(10, 2, 10, 2), MinHeight = 0, FontSize = 12 };
        if (accent) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        AutomationProperties.SetAutomationId(button, id);
        button.Click += (_, _) => click();
        return button;
    }

    static ScrollViewer Scroll(UIElement content) => new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

    // ---- Search ----

    TextBlock? searchSummary;

    UIElement SearchPage()
    {
        var page = new StackPanel { Spacing = 10 };
        var row = new Grid { ColumnSpacing = 2 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchBox = Field("Search terminal · Ctrl+F", Panel.SearchQuery, "terminalSearchField", text => Panel.SearchQuery = text);
        searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
                    .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                if (shift) Panel.FindPrevious(); else Panel.FindNext();
                e.Handled = true;
            }
            else if (e.Key == VirtualKey.Escape)
            {
                Panel.ClearSearch();
                hub.ActivePane?.View?.FocusTerminal();
                e.Handled = true;
            }
        };
        row.Children.Add(searchBox);
        var up = IconButton("", "Find previous (Shift+Enter)", "findPrevious", Panel.FindPrevious);
        var down = IconButton("", "Find next (Enter)", "findNext", Panel.FindNext);
        Grid.SetColumn(up, 1);
        Grid.SetColumn(down, 2);
        row.Children.Add(up);
        row.Children.Add(down);
        page.Children.Add(row);
        searchSummary = Label(Panel.SearchSummary, 12, secondary: true);
        AutomationProperties.SetAutomationId(searchSummary, "searchSummary");
        page.Children.Add(searchSummary);
        page.Children.Add(Check("Match case", Panel.SearchCaseSensitive, "searchMatchCase", v => Panel.SearchCaseSensitive = v));
        page.Children.Add(Check("Regular expression", Panel.SearchRegex, "searchRegex", v => Panel.SearchRegex = v));
        DispatcherQueue.TryEnqueue(FocusSearch);
        return page;
    }

    void FocusSearch()
    {
        searchBox?.Focus(FocusState.Programmatic);
        searchBox?.SelectAll();
    }

    CheckBox Check(string text, bool value, string id, Action<bool> changed)
    {
        var box = new CheckBox { Content = Label(text), IsChecked = value };
        AutomationProperties.SetAutomationId(box, id);
        box.Checked += (_, _) => changed(true);
        box.Unchecked += (_, _) => changed(false);
        return box;
    }

    Button IconButton(string glyph, string tip, string id, Action click)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 12, Foreground = Solid(chrome.SecondaryText) },
            Padding = new Thickness(8, 6, 8, 6), MinHeight = 0, BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        ToolTipService.SetToolTip(button, tip);
        AutomationProperties.SetName(button, tip);
        AutomationProperties.SetAutomationId(button, id);
        button.Click += (_, _) => click();
        return button;
    }

    // ---- Snippets ----

    UIElement SnippetsPage()
    {
        Panel.ReloadSnippets();
        var page = new Grid { RowSpacing = 8 };
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var add = new Button { Content = "New Snippet" };
        AutomationProperties.SetAutomationId(add, "newSnippet");
        add.Click += (_, _) => { editing = TerminalSidePanel.DraftSnippet(); drawn = null; Refresh(); };
        top.Children.Add(add);
        page.Children.Add(top);
        var list = new StackPanel { Spacing = 2 };
        var search = Field("Search snippets", Panel.SnippetQuery, "snippetSearch", text =>
        {
            Panel.SnippetQuery = text;
            drawn = null;
        });
        search.LostFocus += (_, _) => { if (drawn is null) Refresh(); };
        search.TextChanged += (_, _) => FillSnippets(list);
        Grid.SetRow(search, 1);
        page.Children.Add(search);
        FillSnippets(list);
        var scroll = Scroll(list);
        Grid.SetRow(scroll, 2);
        page.Children.Add(scroll);
        return page;
    }

    void FillSnippets(StackPanel list)
    {
        list.Children.Clear();
        if (Panel.SnippetError is { } error) list.Children.Add(new TextBlock { Text = error, Foreground = global::NetKitty.App.Shell.ThemeBrushes.Get("NkAccentDangerBrush"), TextWrapping = TextWrapping.Wrap });
        if (!Panel.HasSnippets)
        {
            list.Children.Add(Empty("", "Create snippets from your commands", "Keep the commands you use most and run them in one click."));
            return;
        }
        if (Panel.SnippetGroups.Count == 0)
        {
            list.Children.Add(Empty("", "No snippets match", ""));
            return;
        }
        foreach (var group in Panel.SnippetGroups)
        {
            if (group.Package is { } package)
                list.Children.Add(new TextBlock { Text = $"{package} · {group.Snippets.Count}", FontSize = 12, Margin = new Thickness(4, 8, 0, 2), Foreground = Solid(chrome.SecondaryText) });
            foreach (var snippet in group.Snippets) list.Children.Add(SnippetRow(snippet));
        }
    }

    UIElement SnippetRow(SnippetRecord snippet)
    {
        var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(8, 6, 8, 6), MinHeight = 46, CornerRadius = new CornerRadius(8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new Border
        {
            Width = 26, Height = 26, CornerRadius = new CornerRadius(6), Background = Solid(chrome.Surface), VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = "", FontSize = 12, Foreground = Solid(chrome.SecondaryText) },
        });
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var name = Label(SnippetText.Title(snippet), 14, bold: true);
        name.TextWrapping = TextWrapping.NoWrap;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        text.Children.Add(name);
        text.Children.Add(new TextBlock
        {
            Text = SnippetText.Preview(snippet.Script), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
            FontFamily = (FontFamily)Application.Current.Resources["NkFontMono"], Foreground = Solid(chrome.SecondaryText),
        });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(Chip("Paste", "snippetPaste", false, () => Panel.SendSnippet(snippet, false)));
        buttons.Children.Add(Chip("Run", "snippetRun", true, () => Panel.SendSnippet(snippet, true)));
        Grid.SetColumn(buttons, 2);
        row.Children.Add(buttons);
        row.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        row.PointerEntered += (_, _) =>
        {
            row.Background = Solid(chrome.Surface);
            buttons.Visibility = Panel.CanSend ? Visibility.Visible : Visibility.Collapsed;
        };
        row.PointerExited += (_, _) =>
        {
            row.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            buttons.Visibility = Visibility.Collapsed;
        };
        var menu = new MenuFlyout();
        void Item(string title, Action action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = title, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Item("Paste", () => Panel.SendSnippet(snippet, false), Panel.CanSend);
        Item("Run", () => Panel.SendSnippet(snippet, true), Panel.CanSend);
        menu.Items.Add(new MenuFlyoutSeparator());
        Item("Edit…", () => { editing = snippet; drawn = null; Refresh(); }, !snippet.ReadOnly);
        Item("Delete", () => { Panel.DeleteSnippet(snippet); drawn = null; Refresh(); }, !snippet.ReadOnly);
        row.ContextFlyout = menu;
        AutomationProperties.SetName(row, SnippetText.Title(snippet));
        AutomationProperties.SetAutomationId(row, "snippetRow");
        return row;
    }

    UIElement SnippetEditor(SnippetRecord snippet)
    {
        var page = new StackPanel { Spacing = 10 };
        page.Children.Add(Label(snippet.Id is null ? "New Snippet" : "Edit Snippet", 15, bold: true));
        var name = new TextBox { Header = "Name", Text = snippet.Label };
        AutomationProperties.SetAutomationId(name, "snippetName");
        var script = new TextBox
        {
            Header = "Script", Text = snippet.Script, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 140,
            FontFamily = (FontFamily)Application.Current.Resources["NkFontMono"], IsSpellCheckEnabled = false,
        };
        AutomationProperties.SetAutomationId(script, "snippetScript");
        var package = new TextBox { Header = "Package", Text = snippet.Package() ?? "", PlaceholderText = "Optional" };
        AutomationProperties.SetAutomationId(package, "snippetPackage");
        page.Children.Add(name);
        page.Children.Add(script);
        page.Children.Add(package);
        if (Panel.SnippetError is { } error) page.Children.Add(new TextBlock { Text = error, Foreground = global::NetKitty.App.Shell.ThemeBrushes.Get("NkAccentDangerBrush"), TextWrapping = TextWrapping.Wrap });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(Chip("Cancel", "snippetCancel", false, () => { editing = null; drawn = null; Refresh(); }));
        buttons.Children.Add(Chip("Save", "snippetSave", true, () =>
        {
            var saved = (snippet with { Label = name.Text.Trim(), Script = script.Text.Replace("\r\n", "\n").Replace('\r', '\n') })
                .WithPackage(package.Text);
            if (saved.Script.Trim().Length == 0) return;
            if (Panel.SaveSnippet(saved)) editing = null;
            drawn = null;
            Refresh();
        }));
        page.Children.Add(buttons);
        return Scroll(page);
    }

    // ---- History ----

    UIElement HistoryPage()
    {
        var page = new Grid { RowSpacing = 8 };
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var search = Field("Search history", Panel.HistoryQuery, "historySearch", text =>
        {
            Panel.HistoryQuery = text;
            FillHistory();
        });
        search.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            var first = Panel.SentRows().Concat(Panel.ServerRows()).FirstOrDefault();
            if (first is not null && Panel.CanSend) Panel.SendHistory(first, run: true);
            e.Handled = true;
        };
        page.Children.Add(search);
        historyList = new StackPanel { Spacing = 2 };
        var scroll = Scroll(historyList);
        Grid.SetRow(scroll, 1);
        page.Children.Add(scroll);
        FillHistory();
        return page;
    }

    void FillHistory()
    {
        if (historyList is null) return;
        historyList.Children.Clear();
        var sent = Panel.SentRows();
        var server = Panel.ServerRows();
        if (hub.ActivePane is not null) historyList.Children.Add(ServerBar(server.Count));
        if (sent.Count + server.Count == 0)
        {
            historyList.Children.Add(Panel.HistoryQuery.Length > 0
                ? Empty("", "Nothing matches", "")
                : Empty("", "Nothing here yet",
                    "Load the host’s own history, or paste and run snippets. What you type is never recorded."));
            return;
        }
        if (sent.Count > 0)
        {
            if (server.Count > 0) historyList.Children.Add(Label("Sent from NetKitty", 12, secondary: true));
            foreach (var row in sent) historyList.Children.Add(HistoryRow(row));
        }
        if (server.Count > 0)
        {
            if (sent.Count > 0) historyList.Children.Add(Label("On the server", 12, secondary: true));
            foreach (var row in server) historyList.Children.Add(HistoryRow(row));
        }
        if (hub.Sent.Entries.Count > 0)
        {
            var clear = new HyperlinkButton { Content = "Clear Sent Commands" };
            AutomationProperties.SetAutomationId(clear, "clearSentCommands");
            clear.Click += (_, _) => { hub.Sent.Clear(); FillHistory(); };
            historyList.Children.Add(clear);
        }
    }

    UIElement ServerBar(int shown)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 6) };
        switch (Panel.ServerState)
        {
            case null:
            {
                var load = new Button { Content = "Load history from server", IsEnabled = Panel.CanLoadServerHistory };
                ToolTipService.SetToolTip(load, "Reads ~/.bash_history, ~/.zsh_history and fish's history once, over SFTP. Nothing is saved.");
                AutomationProperties.SetAutomationId(load, "loadServerHistory");
                load.Click += (_, _) => { _ = Panel.LoadServerHistory(); FillHistory(); };
                bar.Children.Add(load);
                break;
            }
            case HostHistoryState.Loading:
                bar.Children.Add(new ProgressRing { IsActive = true, Width = 16, Height = 16 });
                bar.Children.Add(Label("Reading the history files…", 12, secondary: true));
                break;
            case HostHistoryState.Loaded:
                bar.Children.Add(Label(Panel.ServerSummary(shown), 12, secondary: true));
                bar.Children.Add(IconButton("", "Read the files again", "reloadServerHistory", () => { _ = Panel.LoadServerHistory(); FillHistory(); }));
                break;
            case HostHistoryState.Failed failed:
                bar.Children.Add(Label(failed.Message, 12, secondary: true));
                bar.Children.Add(Chip("Try Again", "retryServerHistory", false, () => { _ = Panel.LoadServerHistory(); FillHistory(); }));
                break;
        }
        return bar;
    }

    UIElement HistoryRow(TerminalSidePanel.HistoryRow row)
    {
        var grid = new Grid { ColumnSpacing = 6, Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock
        {
            Text = row.Preview, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis,
            FontFamily = (FontFamily)Application.Current.Resources["NkFontMono"], Foreground = Solid(chrome.Text),
        });
        if (row.Subtitle is { } subtitle) text.Children.Add(Label(subtitle, 11, secondary: true));
        grid.Children.Add(text);
        var run = IconButton("", "Run", "historyRun", () => Panel.SendHistory(row, true));
        run.Visibility = Visibility.Collapsed;
        Grid.SetColumn(run, 1);
        grid.Children.Add(run);
        if (row.Command.Contains('\n')) ToolTipService.SetToolTip(grid, row.Command);
        grid.PointerEntered += (_, _) => { grid.Background = Solid(chrome.Surface); run.Visibility = Panel.CanSend ? Visibility.Visible : Visibility.Collapsed; };
        grid.PointerExited += (_, _) => { grid.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent); run.Visibility = Visibility.Collapsed; };
        grid.Tapped += (_, _) => { if (Panel.CanSend) Panel.SendHistory(row, false); };
        AutomationProperties.SetName(grid, row.Command);
        AutomationProperties.SetAutomationId(grid, row.FromServer ? "serverHistoryRow" : "sentHistoryRow");
        return grid;
    }

    // ---- Ask AI ----

    UIElement AIPage()
    {
        var ai = hub.AskAI;
        ai.TerminalChanged();
        var page = new StackPanel { Spacing = 10 };
        if (!ai.IsConfigured)
        {
            page.Children.Add(Empty("", "Ask AI for a command",
                "Add an API key for an OpenAI-compatible service in Settings → AI. Your key stays on this PC."));
            var open = Chip("Open Settings", "openAISettings", true, () => App.ShowSettings("AI"));
            open.HorizontalAlignment = HorizontalAlignment.Center;
            page.Children.Add(open);
            return page;
        }
        page.Children.Add(Label(ai.SystemLabel, 12, secondary: true));
        var request = new TextBox
        {
            PlaceholderText = "Describe what to do, such as “find the 10 largest files here”",
            Text = ai.Request, AcceptsReturn = false, TextWrapping = TextWrapping.Wrap,
        };
        AutomationProperties.SetAutomationId(request, "askAIRequest");
        request.TextChanged += (_, _) => ai.Request = request.Text;
        request.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter && ai.AskCommand.CanExecute(null)) { ai.AskCommand.Execute(null); e.Handled = true; }
        };
        page.Children.Add(request);
        page.Children.Add(Check("Include the last output", ai.IncludeOutput, "askAIIncludeOutput", v => ai.IncludeOutput = v));
        var status = new StackPanel { Spacing = 8 };
        var ask = Chip("Ask", "askAI", true, () => ai.AskCommand.Execute(null));
        ask.HorizontalAlignment = HorizontalAlignment.Right;
        page.Children.Add(ask);
        page.Children.Add(status);
        void Draw()
        {
            status.Children.Clear();
            ask.IsEnabled = ai.AskCommand.CanExecute(null);
            if (ai.IsWorking)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                row.Children.Add(new ProgressRing { IsActive = true, Width = 16, Height = 16 });
                row.Children.Add(Chip("Cancel", "askAICancel", false, ai.Cancel));
                status.Children.Add(row);
            }
            if (ai.Error is { } error)
                status.Children.Add(new TextBlock { Text = error, TextWrapping = TextWrapping.Wrap, Foreground = global::NetKitty.App.Shell.ThemeBrushes.Get("NkAccentDangerBrush") });
            if (ai.HasCommand)
            {
                var command = new TextBox
                {
                    Text = ai.Command, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, IsSpellCheckEnabled = false,
                    FontFamily = (FontFamily)Application.Current.Resources["NkFontMono"],
                };
                AutomationProperties.SetAutomationId(command, "askAICommand");
                command.TextChanged += (_, _) => ai.Command = command.Text;
                status.Children.Add(command);
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
                buttons.Children.Add(Chip("Paste", "askAIPaste", false, () => ai.PasteCommand.Execute(null)));
                buttons.Children.Add(Chip("Run", "askAIRun", true, () => ai.RunCommand.Execute(null)));
                status.Children.Add(buttons);
                status.Children.Add(Label("Check a command before you run it: AI can be wrong.", 11, secondary: true));
            }
        }
        PropertyChangedEventHandler changed = (_, e) =>
        {
            if (e.PropertyName is nameof(ai.Command) && status.Children.OfType<TextBox>().Any()) return; // the user is editing
            DispatcherQueue.TryEnqueue(Draw);
        };
        ai.PropertyChanged += changed;
        page.Unloaded += (_, _) => ai.PropertyChanged -= changed;
        Draw();
        return Scroll(page);
    }

    // ---- Appearance ----

    UIElement AppearancePage()
    {
        var settings = hub.Settings;
        var page = new StackPanel { Spacing = 10 };
        var fontRow = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(4),
        };
        var fontHeader = new Grid();
        fontHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fontHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        fontHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        fontHeader.Children.Add(Label("Font", 14, bold: true));
        if (!Panel.FontExpanded)
        {
            var summary = Label(Panel.FontSummary, 13, secondary: true);
            Grid.SetColumn(summary, 1);
            fontHeader.Children.Add(summary);
        }
        var chevron = new FontIcon { Glyph = Panel.FontExpanded ? "" : "", FontSize = 12, Margin = new Thickness(8, 0, 0, 0), Foreground = Solid(chrome.SecondaryText) };
        Grid.SetColumn(chevron, 2);
        fontHeader.Children.Add(chevron);
        fontRow.Content = fontHeader;
        AutomationProperties.SetAutomationId(fontRow, "fontExpander");
        AutomationProperties.SetName(fontRow, Panel.FontExpanded ? "Hide font settings" : "Show font settings");
        fontRow.Click += (_, _) => Panel.FontExpanded = !Panel.FontExpanded;
        page.Children.Add(fontRow);
        if (Panel.FontExpanded)
        {
            var fonts = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var font in TerminalSettings.FontChoices) fonts.Items.Add(TerminalSettings.FontTitle(font));
            fonts.SelectedIndex = Math.Max(0, TerminalSettings.FontChoices.ToList().IndexOf(settings.FontName));
            fonts.SelectionChanged += (_, _) => { if (fonts.SelectedIndex >= 0) settings.FontName = TerminalSettings.FontChoices[fonts.SelectedIndex]; };
            AutomationProperties.SetAutomationId(fonts, "terminalFont");
            page.Children.Add(fonts);
            var size = new Grid { ColumnSpacing = 6 };
            size.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            size.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            size.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            size.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            size.Children.Add(Label("Text Size", 14, secondary: true));
            var minus = IconButton("", "Smaller text (Ctrl+-)", "fontSmaller", settings.DecreaseFont);
            var value = Label(((int)settings.FontSize).ToString(), 14);
            value.VerticalAlignment = VerticalAlignment.Center;
            var plus = IconButton("", "Bigger text (Ctrl+=)", "fontBigger", settings.IncreaseFont);
            Grid.SetColumn(minus, 1);
            Grid.SetColumn(value, 2);
            Grid.SetColumn(plus, 3);
            size.Children.Add(minus);
            size.Children.Add(value);
            size.Children.Add(plus);
            page.Children.Add(size);
        }
        page.Children.Add(new Border { Height = 1, Background = Solid(chrome.Surface) });
        page.Children.Add(Label("Themes", 13, secondary: true));
        if (Panel.ThemedHost is { } host)
        {
            var notice = new Grid { ColumnSpacing = 8 };
            notice.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            notice.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            notice.Children.Add(Label($"Theme for {host.Label} only", 12, secondary: true));
            var reset = Chip("Use Default", "hostThemeUseDefault", false, Panel.UseDefaultTheme);
            Grid.SetColumn(reset, 1);
            notice.Children.Add(reset);
            AutomationProperties.SetAutomationId(notice, "hostThemeNotice");
            page.Children.Add(notice);
        }
        var dark = ActualTheme == ElementTheme.Dark;
        page.Children.Add(ThemeRow(TerminalTheme.System(dark), "Match System", TerminalTheme.SystemId, system: true));
        FrameworkElement? selected = null;
        foreach (var theme in TerminalTheme.Catalog)
        {
            var row = ThemeRow(theme, theme.Name, theme.Id);
            if (theme.Id == Panel.SelectedThemeId) selected = row;
            page.Children.Add(row);
        }
        var scroll = Scroll(page);
        // The theme in use is in view when the page opens, as in Termius.
        if (selected is not null)
            scroll.Loaded += (_, _) => selected.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5, AnimationDesired = false });
        return scroll;
    }

    FrameworkElement ThemeRow(TerminalTheme theme, string name, string id, bool system = false)
    {
        var isSelected = Panel.SelectedThemeId == id;
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8), BorderThickness = new Thickness(0),
            Background = isSelected ? Solid(chrome.Surface) : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(system ? SystemSwatch() : Swatch(theme));
        var label = Label(name, 14);
        label.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);
        if (isSelected)
        {
            var check = new FontIcon { Glyph = "", FontSize = 14, Foreground = Solid(chrome.Accent) };
            Grid.SetColumn(check, 2);
            grid.Children.Add(check);
        }
        button.Content = grid;
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetAutomationId(button, "theme-" + id);
        button.Click += (_, _) => Panel.PickTheme(id);
        return button;
    }

    /// A small picture of a terminal in the theme's colours, 62×40, as NKThemeCard.
    UIElement Swatch(TerminalTheme theme)
    {
        var canvas = new Canvas { Width = 62, Height = 40 };
        canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Width = 62, Height = 40, RadiusX = 6, RadiusY = 6, Fill = Solid(theme.Background), Stroke = Solid(chrome.Selected), StrokeThickness = 1 });
        void Bar(double x, double y, double w, uint color)
        {
            var bar = new Microsoft.UI.Xaml.Shapes.Rectangle { Width = w, Height = 3, RadiusX = 1.5, RadiusY = 1.5, Fill = Solid(color) };
            Canvas.SetLeft(bar, x);
            Canvas.SetTop(bar, y);
            canvas.Children.Add(bar);
        }
        Bar(8, 8, 46, theme.Foreground);
        Bar(8, 15, 46, theme.Ansi.Length > 8 ? theme.Ansi[8] : theme.Foreground);
        Bar(8, 24, 12, theme.Ansi.Length > 2 ? theme.Ansi[2] : theme.Foreground);
        Bar(23, 24, 14, theme.Ansi.Length > 4 ? theme.Ansi[4] : theme.Foreground);
        Bar(40, 24, 8, theme.Foreground);
        Bar(51, 22, 3, theme.Cursor);
        return canvas;
    }

    UIElement SystemSwatch()
    {
        var grid = new Grid { Width = 62, Height = 40, CornerRadius = new CornerRadius(6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var left = new Border { Background = Solid(TerminalTheme.System(true).Background) };
        var right = new Border { Background = Solid(TerminalTheme.System(false).Background) };
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }
}
