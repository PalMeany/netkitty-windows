using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NetKitty.Logic.App;
using NetKitty.Logic.Sftp;
using NetKitty.Logic.Shell;
using NetKitty.Logic.Terminal;
using Windows.Graphics;
using Windows.System;
using Windows.UI.Core;

namespace NetKitty.App.Shell;

/// The main window: title-bar tabs, the selected tab's view, and the phase cover. Views are
/// created once per tab and kept alive while the tab exists.
public sealed partial class MainWindow : Window
{
    public AppModel Model { get; }

    /// Views for tab content types, so an area can show its own model in a tab without
    /// editing this file: `MainWindow.ViewFactories[typeof(WorkspaceModel)] = (m, app) => …`.
    public static Dictionary<Type, Func<object, AppModel, UIElement>> ViewFactories { get; } = new()
    {
        [typeof(TerminalTabModel)] = (content, _) => new NetKitty.App.Terminal.TerminalView((TerminalTabModel)content),
        [typeof(SftpTabModel)] = (content, _) => new NetKitty.App.Sftp.SftpView((SftpTabModel)content),
    };

    /// Items added to a session tab's context menu by other areas (Split, Broadcast, Share…).
    public static List<Func<TabItem, AppModel, IEnumerable<MenuFlyoutItemBase>>> TabMenuExtensions { get; } = new();

    /// The title-bar extras panel, for other areas' buttons (the terminal's side panel).
    public Panel TitleToolsPanel => TitleToolsExtra;

    readonly Dictionary<Guid, UIElement> views = new();
    readonly Dictionary<Guid, SessionTabButton> tabButtons = new();
    readonly List<IDisposable> registrations = new();
    readonly AutoLockMonitor lockMonitor;
    readonly CommandPaletteHost palette;
    public Sheets Sheets { get; }
    bool closingConfirmed;

    public MainWindow(AppModel model)
    {
        Model = model;
        InitializeComponent();
        AppWindow.SetIcon("Assets/NetKitty.ico");
        AppWindow.Resize(new SizeInt32(1280, 800));
        SetUpTitleBar();

        Sheets = new Sheets(SheetHost);
        Root.Loaded += (_, _) => Sheets.Register(Root.XamlRoot);
        palette = new CommandPaletteHost(this, OverlayHost);
        VaultSwitcherHost.Content = new NetKitty.App.Teams.VaultSwitcher(model);
        model.PaletteRequested += (mode, pick, prompt) => palette.Open(mode, pick, prompt);
        lockMonitor = new AutoLockMonitor(this, model.AutoLock);

        model.Tabs.ConfirmClose = ConfirmClose;
        model.Tabs.Items.CollectionChanged += OnTabsChanged;
        model.Tabs.PropertyChanged += OnTabsPropertyChanged;
        model.PropertyChanged += OnModelPropertyChanged;
        model.Sync.PropertyChanged += (_, _) => UpdateSyncGlyph();
        model.Tabs.TabClosed += OnTabClosed;

        foreach (var tab in model.Tabs.Sessions) AddTabButton(tab);
        RegisterCommands();
        ToolTipService.SetToolTip(NewTabButton, Shortcuts.Help("New tab", ShortcutAction.NewTab));
        ToolTipService.SetToolTip(LockButton, Shortcuts.Help("Lock NetKitty", ShortcutAction.Lock));
        ToolTipService.SetToolTip(SettingsButton, Shortcuts.Help("Settings", ShortcutAction.Settings));
        UpdateTabs();
        UpdatePhase();
        UpdateSyncGlyph();

        Root.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnPreviewKeyDown), true);
        Root.ActualThemeChanged += (_, _) => UpdateCaptionButtons();
        AppWindow.Closing += OnClosing;
        Closed += (_, _) =>
        {
            lockMonitor.Dispose();
            registrations.ForEach(r => r.Dispose());
        };

        ThemeManager.Track(this);
    }

    public FrameworkElement RootElement => Root;

    // Title bar

    void SetUpTitleBar()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarArea);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        UpdateCaptionButtons();
        TitleBarArea.SizeChanged += (_, _) => UpdateDragRegions();
        TabStrip.SizeChanged += (_, _) => UpdateDragRegions();
        TitleTools.SizeChanged += (_, _) => UpdateDragRegions();
        SessionStrip.SizeChanged += (_, _) => UpdateDragRegions();
        Root.Loaded += (_, _) => UpdateDragRegions();
    }

    /// Caption buttons on our title bar colours, in the current theme.
    void UpdateCaptionButtons()
    {
        var bar = AppWindow.TitleBar;
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = ThemeColor("NkTextPrimary");
        bar.ButtonHoverForegroundColor = ThemeColor("NkTextPrimary");
        bar.ButtonHoverBackgroundColor = ThemeColor("NkBgHover");
        bar.ButtonPressedBackgroundColor = ThemeColor("NkBgSelected");
        bar.ButtonInactiveForegroundColor = ThemeColor("NkTextTertiary");
    }

    Windows.UI.Color ThemeColor(string key) => ThemeManager.Color(Root, key);

    /// The tabs and the right-hand buttons take clicks; the rest of the bar drags the window.
    void UpdateDragRegions()
    {
        if (Root.XamlRoot is null) return;
        // Minimized, the window has nothing to lay out, and its insets are not to be trusted.
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized }) return;
        var scale = Root.XamlRoot.RasterizationScale;
        if (TitleBarInsets.Column(AppWindow.TitleBar.RightInset, scale) is { } right) CaptionColumn.Width = new GridLength(right);
        if (TitleBarInsets.Column(AppWindow.TitleBar.LeftInset, scale) is { } left) LeftInsetColumn.Width = new GridLength(left);
        var rects = new List<RectInt32>();
        foreach (var element in new FrameworkElement[] { TabStrip, TitleTools })
        {
            if (element.Visibility != Visibility.Visible || element.ActualWidth <= 0) continue;
            var bounds = element.TransformToVisual(null).TransformBounds(
                new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
            rects.Add(new RectInt32(
                (int)Math.Round(bounds.X * scale), (int)Math.Round(bounds.Y * scale),
                (int)Math.Round(bounds.Width * scale), (int)Math.Round(bounds.Height * scale)));
        }
        InputNonClientPointerSource.GetForWindowId(AppWindow.Id)
            .SetRegionRects(NonClientRegionKind.Passthrough, rects.ToArray());
    }

    // Tabs

    void OnTabsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Rebuild the session strip in the model's order; buttons and views are kept.
        var sessions = Model.Tabs.Sessions.ToList();
        foreach (var tab in sessions.Where(t => !tabButtons.ContainsKey(t.Id))) AddTabButton(tab);
        foreach (var gone in tabButtons.Keys.Where(id => sessions.All(t => t.Id != id)).ToList())
        {
            tabButtons.Remove(gone);
        }
        SessionStrip.Children.Clear();
        foreach (var tab in sessions) SessionStrip.Children.Add(tabButtons[tab.Id]);
        UpdateTabs();
    }

    void AddTabButton(TabItem tab)
    {
        var button = new SessionTabButton(tab, Shortcuts.Help("Close tab", ShortcutAction.CloseTab));
        button.Selected += () => Model.Tabs.Select(tab);
        button.CloseRequested += () => _ = Model.Tabs.Close(tab);
        button.ContextRequested += (_, e) => ShowTabMenu(tab, button, e);
        tabButtons[tab.Id] = button;
        if (!SessionStrip.Children.Contains(button)) SessionStrip.Children.Add(button);
    }

    void OnTabClosed(TabItem tab)
    {
        if (views.Remove(tab.Id, out var view)) Body.Children.Remove(view);
        if (view is IDisposable disposable) disposable.Dispose();
    }

    void OnTabsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SessionTabs.Selected)) UpdateTabs();
    }

    void UpdateTabs()
    {
        var selected = Model.Tabs.Selected;
        PaintPinned(VaultsTabButton, selected == Model.Tabs.VaultsTab);
        PaintPinned(SftpTabButton, selected == Model.Tabs.SftpTab);
        TabSeparator.Visibility = Model.Tabs.SessionCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        SessionScroller.MaxWidth = Math.Max(200, TitleBarArea.ActualWidth - 520);
        ShowContent(selected);
        if (selected is { IsPinned: false } && tabButtons.TryGetValue(selected.Id, out var button))
            button.StartBringIntoView();
        DispatcherQueue.TryEnqueue(UpdateDragRegions);
    }

    void PaintPinned(Button button, bool isSelected)
    {
        button.Background = global::NetKitty.App.Shell.ThemeBrushes.Get(isSelected ? "NkBgSelectedBrush" : "NkBgHoverBrush");
        button.Foreground = global::NetKitty.App.Shell.ThemeBrushes.Get(isSelected ? "NkTextPrimaryBrush" : "NkTextSecondaryBrush");
        AutomationSelection.Set(button, isSelected);
    }

    /// Shows the selected tab's view, creating it the first time. The others stay in the
    /// tree, collapsed, so terminals keep their state.
    void ShowContent(TabItem? tab)
    {
        if (tab is null) return;
        if (!views.TryGetValue(tab.Id, out var view))
        {
            view = CreateView(tab);
            views[tab.Id] = view;
            Body.Children.Add(view);
        }
        foreach (var (id, element) in views)
            element.Visibility = id == tab.Id ? Visibility.Visible : Visibility.Collapsed;
        LiveMode.Focus(view as Control);
    }

    UIElement CreateView(TabItem tab)
    {
        if (tab.Kind == TabKind.Vaults) return new NetKitty.App.Vaults.VaultsView(Model);
        if (tab.Content is { } content)
        {
            for (var type = content.GetType(); type is not null; type = type.BaseType)
                if (ViewFactories.TryGetValue(type, out var factory)) return factory(content, Model);
        }
        return new TextBlock
        {
            Text = $"Nothing can show “{tab.DisplayTitle}” yet.",
            Style = (Style)Application.Current.Resources["NkCaptionTextStyle"],
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    void ShowTabMenu(TabItem tab, FrameworkElement anchor, ContextRequestedEventArgs e)
    {
        var menu = new MenuFlyout();
        if (Model.Commands.CanPerform(ShortcutAction.DuplicateTab))
            menu.Items.Add(MenuItem("Duplicate", "duplicateTab", () =>
            {
                Model.Tabs.Select(tab);
                Model.Commands.Perform(ShortcutAction.DuplicateTab);
            }, ShortcutAction.DuplicateTab));
        menu.Items.Add(MenuItem("Rename…", "renameTab", () => _ = RenameTab(tab)));
        var extras = TabMenuExtensions.SelectMany(extension => extension(tab, Model)).ToList();
        if (extras.Count > 0)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            extras.ForEach(menu.Items.Add);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var others = MenuItem("Close Others", "closeOtherTabs", () => _ = Model.Tabs.CloseOthers(tab));
        others.IsEnabled = Model.Tabs.SessionCount > 1;
        menu.Items.Add(others);
        menu.Items.Add(MenuItem("Close", "closeTabMenu", () => _ = Model.Tabs.Close(tab), ShortcutAction.CloseTab));
        if (e.TryGetPosition(anchor, out var point)) menu.ShowAt(anchor, point);
        else menu.ShowAt(anchor);
        e.Handled = true;
    }

    static MenuFlyoutItem MenuItem(string text, string id, Action action, ShortcutAction? shortcut = null)
    {
        var item = new MenuFlyoutItem { Text = text };
        item.Click += (_, _) => action();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(item, id);
        if (shortcut is { } action2 && Shortcuts.Combo(action2) is { } combo) item.KeyboardAcceleratorTextOverride = combo.Text;
        return item;
    }

    async Task RenameTab(TabItem tab)
    {
        var name = await Dialogs.AskText(Root.XamlRoot, "Rename Tab", "Name", tab.DisplayTitle, "Rename");
        if (name is not null) Model.Tabs.Rename(tab, name);
    }

    Task<bool> ConfirmClose(int count) => Dialogs.Confirm(Root.XamlRoot,
        count == 1 ? "Close this session?" : $"Close {count} sessions?",
        "Anything running in it will stop.", "Close");

    void OnVaultsTabClick(object sender, RoutedEventArgs e) => Model.Tabs.ShowVaults();
    void OnSftpTabClick(object sender, RoutedEventArgs e) => Model.Tabs.ShowSftp();
    void OnNewTabClick(object sender, RoutedEventArgs e) => Model.Commands.Perform(ShortcutAction.NewTab);
    void OnLockClick(object sender, RoutedEventArgs e) => Model.Lock();
    void OnSettingsClick(object sender, RoutedEventArgs e) => App.ShowSettings();

    void UpdateSyncGlyph()
    {
        if (!Model.IsSignedIn)
        {
            SyncGlyph.Visibility = Visibility.Collapsed;
            return;
        }
        SyncGlyph.Visibility = Visibility.Visible;
        var failed = Model.Sync.LastError is not null;
        SyncGlyph.Glyph = failed ? "" : Model.Sync.IsSyncing ? "" : "";
        SyncGlyph.Foreground = global::NetKitty.App.Shell.ThemeBrushes.Get(failed ? "NkAccentWarningBrush" : "NkTextSecondaryBrush");
        ToolTipService.SetToolTip(VaultsTabButton, Model.Sync.LastError ?? (Model.Sync.IsSyncing ? "Syncing…" : "Synced"));
    }

    // Phases

    void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppModel.Phase):
            case nameof(AppModel.Status):
                UpdatePhase();
                UpdateSyncGlyph();
                break;
            case nameof(AppModel.CredentialFlow):
                AccountDialogs.Show(this, Model);
                break;
        }
    }

    UIElement? coverView;
    string? coverKind;

    /// Anything but an open vault covers the tabs. Locked keeps the sessions under the cover.
    void UpdatePhase()
    {
        var (kind, factory) = Model.Phase switch
        {
            AppPhase.Launching => ("launching", (Func<UIElement>)(() => new ProgressRing { IsActive = true, Width = 32, Height = 32 })),
            AppPhase.Unavailable => ("unavailable", () => new UnavailableView(Model)),
            AppPhase.Welcome => ("welcome", () => new WelcomeView(Model)),
            AppPhase.Locked => ("locked", () => new LockView(Model)),
            _ when Model.AwaitingFirstVault => ("firstVault", () => new FirstVaultView(Model)),
            _ => ((string?)null, (Func<UIElement>?)null)!,
        };
        var unlocked = kind is null;
        TabStrip.Visibility = unlocked ? Visibility.Visible : Visibility.Collapsed;
        TitleTools.Visibility = unlocked ? Visibility.Visible : Visibility.Collapsed;
        Body.Visibility = unlocked ? Visibility.Visible : Visibility.Collapsed;
        if (!unlocked) palette.Close();
        if (kind != coverKind)
        {
            coverKind = kind;
            coverView = factory?.Invoke();
            Cover.Content = coverView;
        }
        Cover.Visibility = unlocked ? Visibility.Collapsed : Visibility.Visible;
        if (unlocked) ShowContent(Model.Tabs.Selected);
        AccountDialogs.Show(this, Model);
        DispatcherQueue.TryEnqueue(UpdateDragRegions);
    }

    // Keys and commands

    void RegisterCommands()
    {
        var c = Model.Commands;
        bool Unlocked() => Model.Phase == AppPhase.Unlocked;
        registrations.AddRange(
        [
            c.Register(ShortcutAction.NewTab, () => palette.Open(PaletteMode.Hosts), Unlocked),
            c.Register(ShortcutAction.CommandPalette, () => palette.Open(PaletteMode.Hosts), Unlocked),
            c.Register(ShortcutAction.JumpTo, () => palette.Open(PaletteMode.JumpTo), Unlocked),
            c.Register(ShortcutAction.CloseTab, () => _ = Model.Tabs.CloseActive(), Unlocked),
            c.Register(ShortcutAction.NextTab, Model.Tabs.SelectNext, Unlocked),
            c.Register(ShortcutAction.PreviousTab, Model.Tabs.SelectPrevious, Unlocked),
            c.Register(ShortcutAction.SelectTab, i => Model.Tabs.SelectNumber(i + 1), Unlocked),
            c.Register(ShortcutAction.MoveTabLeft, () => Model.Tabs.MoveSelected(-1), Unlocked),
            c.Register(ShortcutAction.MoveTabRight, () => Model.Tabs.MoveSelected(1), Unlocked),
            c.Register(ShortcutAction.ShowVaults, Model.Tabs.ShowVaults, Unlocked),
            c.Register(ShortcutAction.ShowSftp, Model.Tabs.ShowSftp, Unlocked),
            c.Register(ShortcutAction.Lock, Model.Lock, Unlocked),
            c.Register(ShortcutAction.SyncNow, () => _ = Model.SyncNow(), () => Unlocked() && Model.IsSignedIn),
            c.Register(ShortcutAction.Settings, () => App.ShowSettings()),
        ]);
    }

    void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        Model.AutoLock.MarkActive();
        var modifiers = KeyModifiers.None;
        if (IsDown(VirtualKey.Control)) modifiers |= KeyModifiers.Ctrl;
        if (IsDown(VirtualKey.Menu)) modifiers |= KeyModifiers.Alt;
        if (IsDown(VirtualKey.Shift)) modifiers |= KeyModifiers.Shift;
        if (modifiers == KeyModifiers.None && e.Key is not (VirtualKey.F3 or VirtualKey.F6)) return;
        if (KeyCombo.FromVirtualKey((int)e.Key, modifiers) is not { } combo) return;
        var inTerminal = Model.Tabs.Selected?.Kind == TabKind.Terminal;
        if (Model.Commands.TryHandle(combo, inTerminal)) e.Handled = true;
    }

    static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    // Closing

    async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (closingConfirmed) return;
        var live = Model.Tabs.LiveCount;
        var pending = Model.CredentialFlow?.HoldsPendingChange == true;
        if (live == 0 && !pending) return;
        args.Cancel = true;
        var quit = pending
            ? await Dialogs.Confirm(Root.XamlRoot, "Quit before finishing?",
                "Your account change isn’t finished, and it can’t be resumed after quitting. Any credentials you saved for it may not work.",
                "Quit Anyway", "Keep Working")
            : await Dialogs.Confirm(Root.XamlRoot, live == 1 ? "Quit with a session open?" : $"Quit with {live} sessions open?",
                "Anything running in them will stop.", "Quit");
        if (!quit) return;
        closingConfirmed = true;
        Close();
    }
}
