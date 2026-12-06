using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using NetKitty.Logic.Terminal;
using NetKitty.Logic.Workspace;
using Windows.ApplicationModel.DataTransfer;

namespace NetKitty.App.Terminal;

/// One pane's terminal: WebView2 with the xterm.js page (Assets/Terminal), bridged to the
/// pane's model. It is the pane's screen while attached, and its view for search, copy and
/// focus. Output is sent at most once per frame, as base64, and only while the page has
/// parsed enough of what it got (acks), so a flood slows the shell instead of the UI.
public sealed partial class TerminalWebView : UserControl, ITerminalScreen, ITerminalPaneView, IAutocompletePage
{
    /// Unparsed output the page may hold before the pump waits, and where it starts again.
    const long Window = 1 << 20;
    const long Resume = 256 << 10;

    readonly WebView2 web = new();
    readonly TerminalHub hub;
    readonly Action<string> input;
    readonly Action focused;
    readonly List<object> pending = [];
    DispatcherQueueTimer? flushTimer;
    long inFlight;
    bool initializing;
    bool pageReady;
    bool pageStarted;
    bool wasUnloaded;
    bool hasSelection;
    AutocompleteController? autocomplete;
    readonly Dictionary<int, TaskCompletionSource<LineReading?>> lineReads = [];
    int nextRead;

    public TerminalSessionModel Pane { get; }

    /// The user typed in this pane: auto-lock counts it as activity.
    public event Action? Typed;

    AutocompleteController Autocomplete => autocomplete ??= MakeAutocomplete();

    AutocompleteController MakeAutocomplete()
    {
        var made = new AutocompleteController(Pane, hub, this);
        Pane.Closed += made.Dispose;
        return made;
    }

    // ---- IAutocompletePage ----

    public Task<LineReading?> ReadLine()
    {
        if (!pageStarted) return Task.FromResult<LineReading?>(null);
        var id = ++nextRead;
        var read = new TaskCompletionSource<LineReading?>();
        lineReads[id] = read;
        Post(new { type = "readLine", id });
        // A page that never answers (reloading) reads as nothing.
        _ = Task.Delay(1000).ContinueWith(_ => DispatcherQueue.TryEnqueue(() =>
        {
            if (lineReads.Remove(id, out var late)) late.TrySetResult(null);
        }), TaskScheduler.Default);
        return read.Task;
    }

    public void ShowSuggestions(IReadOnlyList<AutocompleteSuggestion> suggestions, int selected, bool aiPending) =>
        Post(new
        {
            type = "suggestions",
            items = suggestions.Select(s => new { text = s.Text, source = SourceTitle(s.Source) }).ToArray(),
            selected,
            aiPending,
        });

    public void HideSuggestions() => Post(new { type = "hideSuggestions" });

    static string SourceTitle(SuggestionSource source) => source switch
    {
        SuggestionSource.Session => "this tab",
        SuggestionSource.History => "history",
        SuggestionSource.Snippet => "snippet",
        SuggestionSource.File => "file",
        SuggestionSource.Folder => "folder",
        _ => "AI",
    };

    /// A shortcut this view does not handle itself (see terminal-core.js `shortcutFor`).
    public event Action<string>? Shortcut;
    public event Action<int, int>? SearchResults;
    public event EventHandler? OutputDrained;

    public TerminalWebView(TerminalSessionModel pane, TerminalHub hub, Action<string> input, Action focused)
    {
        Pane = pane;
        this.hub = hub;
        this.input = input;
        this.focused = focused;
        Content = web;
        AutomationProperties.SetAutomationId(web, "terminal");
        AutomationProperties.SetName(web, "Terminal");
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += (_, _) => SendOptions();
    }

    bool Dark => ActualTheme == ElementTheme.Dark;

    TerminalTheme Theme => hub.Theme(Pane, Dark);

    async void OnLoaded(object sender, RoutedEventArgs e)
    {
        hub.Settings.PropertyChanged += SettingsChanged;
        hub.ThemesChanged += SendOptions;
        if (wasUnloaded && pageStarted && Alive())
        {
            // The page is still there: draw it again from the pane's recent output.
            Post(new { type = "reset" });
            Attach();
            return;
        }
        await Initialize();
    }

    void OnUnloaded(object sender, RoutedEventArgs e)
    {
        wasUnloaded = true;
        hub.Settings.PropertyChanged -= SettingsChanged;
        hub.ThemesChanged -= SendOptions;
        Pane.Screen.Detach(this);
        if (ReferenceEquals(Pane.View, this)) Pane.View = null;
        pending.Clear();
        inFlight = 0;
    }

    bool Alive()
    {
        try { return web.CoreWebView2 is not null; }
        catch (Exception) { return false; }
    }

    async Task Initialize()
    {
        if (initializing) return;
        initializing = true;
        pageReady = pageStarted = false;
        try
        {
            var bg = Theme.Background;
            web.DefaultBackgroundColor = Windows.UI.Color.FromArgb(255, (byte)(bg >> 16), (byte)(bg >> 8), (byte)bg);
            var environment = await TerminalWebHost.Environment();
            await web.EnsureCoreWebView2Async(environment);
            var core = web.CoreWebView2;
            var settings = core.Settings;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.IsPinchZoomEnabled = false;
            settings.IsSwipeNavigationEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.AreHostObjectsAllowed = false;
            settings.IsWebMessageEnabled = true;
#if DEBUG
            settings.AreDevToolsEnabled = true;
#else
            settings.AreDevToolsEnabled = false;
#endif
            core.SetVirtualHostNameToFolderMapping(TerminalWebHost.HostName, TerminalWebHost.AssetsFolder,
                CoreWebView2HostResourceAccessKind.Deny);
            core.NavigationStarting += (_, args) => { if (!TerminalWebHost.IsPage(args.Uri)) args.Cancel = true; };
            core.NewWindowRequested += (_, args) => args.Handled = true;
            core.ProcessFailed += (_, _) => DispatcherQueue.TryEnqueue(() => { pageStarted = false; _ = Initialize(); });
            web.WebMessageReceived += OnMessage;
            web.Source = TerminalWebHost.PageUri;
        }
        catch (Exception error)
        {
            ShowFailure(error);
        }
        finally
        {
            initializing = false;
        }
    }

    /// WebView2 is missing or broken. Windows 11 ships its runtime; Windows 10 may not.
    void ShowFailure(Exception error)
    {
        Content = new TextBlock
        {
            Text = "The terminal can’t start: Microsoft Edge WebView2 is not working on this PC. " +
                   "Install or repair the WebView2 Runtime, then reconnect.\n\n" + error.Message,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(24),
        };
    }

    // ---- Page → C# ----

    void OnMessage(WebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (!TerminalWebHost.IsPage(args.Source)) return;
        JsonDocument document;
        try { document = JsonDocument.Parse(args.WebMessageAsJson); }
        catch (JsonException) { return; }
        using (document)
        {
            var message = document.RootElement;
            if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("type", out var typeElement)) return;
            Handle(typeElement.GetString() ?? "", message);
        }
    }

    static string Text(JsonElement message, string name) =>
        message.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    static int Number(JsonElement message, string name) =>
        message.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) ? n : 0;

    void Handle(string type, JsonElement message)
    {
        switch (type)
        {
            case "ready":
                pageReady = true;
                Post(new { type = "init", options = Options() });
                break;
            case "started":
                pageStarted = true;
                Pane.SizeChanged(Number(message, "cols"), Number(message, "rows"));
                Attach();
                break;
            case "input":
            {
                var data = Text(message, "data");
                input(data);
                Typed?.Invoke();
                Autocomplete.Typed(data);
                break;
            }
            case "line":
            {
                var id = Number(message, "id");
                if (lineReads.Remove(id, out var read))
                    read.TrySetResult(new LineReading(Text(message, "before"), Text(message, "after"),
                        message.TryGetProperty("alt", out var alt) && alt.ValueKind == JsonValueKind.True));
                break;
            }
            case "suggestKey":
                if (Text(message, "key") == "accept") Autocomplete.Accept(Number(message, "index"));
                else Autocomplete.Dismiss();
                break;
            case "cwd":
                Autocomplete.DirectoryReported(Text(message, "data"));
                break;
            case "binary":
                try { Pane.Send(Convert.FromBase64String(Text(message, "data"))); } catch (FormatException) { }
                break;
            case "resize":
                Pane.SizeChanged(Number(message, "cols"), Number(message, "rows"));
                break;
            case "ack":
                inFlight = Math.Max(0, inFlight - Number(message, "bytes"));
                if (inFlight <= Resume) OutputDrained?.Invoke(this, EventArgs.Empty);
                break;
            case "title":
                Pane.TitleChanged(Text(message, "title"));
                break;
            case "bell":
                if (Pane.BellRang(hub.Settings.Bell, shown: IsShown()) && hub.Settings.Bell == BellMode.Sound) MessageBeep(0);
                break;
            case "copy":
                Copy(Text(message, "text"));
                break;
            case "selection":
                hasSelection = message.TryGetProperty("hasSelection", out var has) && has.ValueKind == JsonValueKind.True;
                break;
            case "shortcut":
                HandleShortcut(Text(message, "name"));
                break;
            case "contextMenu":
                ShowMenu(Number(message, "x"), Number(message, "y"));
                break;
            case "focus":
                if (message.TryGetProperty("focused", out var f) && f.ValueKind == JsonValueKind.True)
                {
                    Pane.BellSeen();
                    focused();
                }
                break;
            case "searchResults":
                SearchResults?.Invoke(Number(message, "index"), Number(message, "count"));
                hub.Panel.SearchResultsChanged(Number(message, "index"), Number(message, "count"));
                break;
        }
    }

    bool IsShown() => XamlRoot is not null && Visibility == Visibility.Visible && ActualWidth > 0;

    void Attach()
    {
        pending.Clear();
        inFlight = 0;
        Pane.Screen.Attach(this);
        Pane.View = this;
    }

    void HandleShortcut(string name)
    {
        switch (name)
        {
            case "paste": Paste(); break;
            case "find": hub.Panel.OpenSearch(); break;
            case "side-panel": hub.Panel.Toggle(); break;
            case "font-bigger": hub.Settings.IncreaseFont(); break;
            case "font-smaller": hub.Settings.DecreaseFont(); break;
            case "font-reset": hub.Settings.ResetFont(); break;
            case "reconnect":
                if (Pane.ReconnectSecondsLeft is not null) Pane.ReconnectNow(); else Pane.Reconnect();
                break;
            default:
                // Tab and pane commands: the tab view takes them, or the shell.
                Shortcut?.Invoke(name);
                break;
        }
    }

    // ---- C# → page ----

    Dictionary<string, object> Options() => hub.Settings.PageOptions(Theme);

    void SettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => SendOptions();

    void SendOptions()
    {
        if (!pageReady) return;
        var bg = Theme.Background;
        web.DefaultBackgroundColor = Windows.UI.Color.FromArgb(255, (byte)(bg >> 16), (byte)(bg >> 8), (byte)bg);
        Post(new { type = "options", options = Options() });
    }

    void Post(object message)
    {
        if (!Alive()) return;
        try { web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message)); }
        catch (Exception) { /* the page is going away; the next attach draws it again */ }
    }

    public bool CanAcceptOutput => pageStarted && inFlight < Window;

    public void Show(byte[] bytes)
    {
        pending.Add(bytes);
        inFlight += bytes.Length;
        ScheduleFlush();
    }

    public void ShowText(string text)
    {
        pending.Add(text);
        ScheduleFlush();
    }

    void ScheduleFlush()
    {
        if (flushTimer is null)
        {
            flushTimer = DispatcherQueue.CreateTimer();
            flushTimer.Interval = TimeSpan.FromMilliseconds(8);
            flushTimer.IsRepeating = false;
            flushTimer.Tick += (_, _) => Flush();
        }
        if (!flushTimer.IsRunning) flushTimer.Start();
    }

    /// One message per run of bytes: what arrived during the last frame.
    void Flush()
    {
        var batch = new List<byte>();
        foreach (var item in pending)
        {
            if (item is byte[] bytes)
            {
                batch.AddRange(bytes);
                continue;
            }
            if (batch.Count > 0)
            {
                Post(new { type = "output", data = Convert.ToBase64String(batch.ToArray()) });
                batch.Clear();
            }
            Post(new { type = "text", text = (string)item });
        }
        if (batch.Count > 0) Post(new { type = "output", data = Convert.ToBase64String(batch.ToArray()) });
        pending.Clear();
    }

    // ---- ITerminalPaneView ----

    public void FocusTerminal()
    {
        web.Focus(FocusState.Programmatic);
        Post(new { type = "focus" });
    }

    public void Search(string query, bool caseSensitive, bool regex, bool backwards, bool incremental) =>
        Post(new { type = "search", query, caseSensitive, regex, direction = backwards ? "previous" : "next", incremental });

    public void ClearSearch() => Post(new { type = "searchClear" });

    public void CopySelection() => Post(new { type = "copy" });

    public async void Paste()
    {
        try
        {
            var content = Clipboard.GetContent();
            if (!content.Contains(StandardDataFormats.Text)) return;
            var text = await content.GetTextAsync();
            if (!string.IsNullOrEmpty(text)) Post(new { type = "paste", text });
        }
        catch (Exception) { /* the clipboard is busy with another app */ }
    }

    public void SelectAll() => Post(new { type = "selectAll" });

    public void ClearScreen()
    {
        Pane.Screen.Forget();
        Post(new { type = "clear" });
    }

    static void Copy(string text)
    {
        if (text.Length == 0) return;
        var package = new DataPackage();
        package.SetText(text);
        try { Clipboard.SetContent(package); } catch (Exception) { }
    }

    void ShowMenu(int x, int y)
    {
        var menu = new MenuFlyout();
        void Item(string text, string glyph, string id, Action action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
            AutomationProperties.SetAutomationId(item, id);
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Item("Copy", "", "terminalMenuCopy", CopySelection, hasSelection);
        Item("Paste", "", "terminalMenuPaste", Paste);
        Item("Select All", "", "terminalMenuSelectAll", SelectAll);
        Item("Clear Screen", "", "terminalMenuClear", ClearScreen);
        menu.Items.Add(new MenuFlyoutSeparator());
        Item("Find…", "", "terminalMenuFind", hub.Panel.OpenSearch);
        Item("Split Right", "", "terminalMenuSplitRight", () => Shortcut?.Invoke("split-right"));
        Item("Split Down", "", "terminalMenuSplitDown", () => Shortcut?.Invoke("split-down"));
        menu.Items.Add(new MenuFlyoutSeparator());
        Item(Pane.IsRecording ? "Stop Recording Output" : "Start Recording Output", "", "terminalMenuRecord",
            () => hub.ToggleRecording(Pane));
        menu.ShowAt(web, new Windows.Foundation.Point(x, y));
    }

    [DllImport("user32.dll")]
    static extern bool MessageBeep(uint type);
}
