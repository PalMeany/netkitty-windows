using System.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NetKitty.Logic.Terminal;
using NetKitty.Logic.Workspace;

namespace NetKitty.App.Terminal;

/// One pane of a terminal tab: header (when split), terminal, connecting screen and the bar
/// under a stopped session. The tab view keeps one per pane and lays them out.
public sealed partial class TerminalPaneView : UserControl
{
    public TerminalSessionModel Pane { get; }
    public TerminalWebView Terminal { get; }
    readonly TerminalHub hub;
    TerminalTabModel tab;
    ConnectionView? connection;

    public TerminalPaneView(TerminalSessionModel pane, TerminalTabModel tab, TerminalHub hub)
    {
        Pane = pane;
        this.tab = tab;
        this.hub = hub;
        InitializeComponent();
        Terminal = new TerminalWebView(pane, hub, text => this.tab.InputText(text, pane.Id), () => this.tab.Focus(pane.Id));
        Terminal.Shortcut += name => ShortcutPressed?.Invoke(this, name);
        TerminalHost.Content = Terminal;
        Loaded += (_, _) =>
        {
            pane.PropertyChanged += PaneChanged;
            hub.ThemesChanged += Refresh;
            hub.Settings.PropertyChanged += SettingsChanged;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            pane.PropertyChanged -= PaneChanged;
            hub.ThemesChanged -= Refresh;
            hub.Settings.PropertyChanged -= SettingsChanged;
        };
        PointerPressed += (_, _) => this.tab.Focus(pane.Id);
    }

    /// A shortcut the terminal did not handle: the tab view takes it.
    public event Action<TerminalPaneView, string>? ShortcutPressed;

    /// Close on the connecting screen or the header.
    public event Action<TerminalPaneView>? CloseRequested;

    /// The pane moved to another tab.
    public void MoveTo(TerminalTabModel newTab)
    {
        tab = newTab;
        Refresh();
    }

    void PaneChanged(object? sender, PropertyChangedEventArgs e) => DispatcherQueue.TryEnqueue(Refresh);
    void SettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TerminalSettings.ThemeId)) Refresh();
    }

    static SolidColorBrush Solid(uint rgb, byte alpha = 255) =>
        new(Windows.UI.Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    /// Draws the pane as it stands: chrome colours from its theme, focus, broadcast, the
    /// connecting screen and the bar.
    public void Refresh()
    {
        var theme = hub.Theme(Pane, ActualTheme == ElementTheme.Dark);
        var chrome = TerminalChrome.Derive(theme);
        var split = tab.IsSplit;
        var focused = ReferenceEquals(tab.Focused, Pane);
        var broadcastTarget = tab.Broadcast && tab.InputTargets(tab.Focused.Id).Contains(Pane.Id);

        Frame.Background = Solid(chrome.Terminal);
        Frame.BorderBrush = !split ? Solid(chrome.Terminal)
            : tab.Broadcast && broadcastTarget ? Solid(chrome.Warning)
            : focused ? Solid(chrome.Accent) : Solid(chrome.Surface);
        Frame.BorderThickness = new Thickness(split ? (focused || broadcastTarget ? 2 : 1) : 0);

        Header.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        Header.Background = Solid(chrome.Background);
        HeaderTitle.Text = Pane.Title;
        HeaderTitle.Foreground = Solid(focused ? chrome.Text : chrome.SecondaryText);
        HeaderBadgeText.Text = ConnectionScreen.Initial(Pane.HostLabel);
        BroadcastButton.IsChecked = tab.Broadcast;
        BroadcastButton.Visibility = split && focused ? Visibility.Visible : Visibility.Collapsed;
        ZoomIcon.Glyph = tab.Zoomed == Pane.Id ? "" : "";

        // The connecting screen covers the terminal while connecting or failed, and for the
        // review of a changed key.
        var keyChanged = Pane.Connection?.State is ConnectionState.Failed { Problem: ConnectionProblem.HostKeyChanged };
        var showScreen = keyChanged || (Pane.IsConnecting && Pane.ReconnectSchedule.Current is not ReconnectSchedule.State.Trying)
            || Pane.Failure is not null && Pane.ReconnectSecondsLeft is null;
        if (showScreen && connection is null)
        {
            connection = new ConnectionView(Pane, hub);
            connection.CloseRequested += () => CloseRequested?.Invoke(this);
        }
        OverlayHost.Content = showScreen ? connection : null;

        var line = Pane.EndedLine;
        EndedBar.Visibility = line is null ? Visibility.Collapsed : Visibility.Visible;
        EndedBar.Background = Solid(chrome.Surface);
        EndedText.Text = line ?? "";
        EndedText.Foreground = Solid(chrome.Text);
        var countingDown = Pane.ReconnectSecondsLeft is not null;
        EndedIcon.Glyph = countingDown ? "" : "";
        EndedIcon.Foreground = Solid(chrome.SecondaryText);
        EndedDetail.Text = countingDown ? Pane.ReconnectError ?? "" : "";
        EndedDetail.Visibility = EndedDetail.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        EndedDetail.Foreground = Solid(chrome.SecondaryText);
        CancelReconnectButton.Visibility = countingDown ? Visibility.Visible : Visibility.Collapsed;
        ReconnectButton.Content = countingDown ? "Reconnect Now" : "Reconnect";
    }

    void OnBroadcast(object sender, RoutedEventArgs e)
    {
        tab.Broadcast = !tab.Broadcast;
        Terminal.FocusTerminal();
    }

    void OnZoom(object sender, RoutedEventArgs e) => tab.ToggleZoom(Pane.Id);

    void OnClosePane(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this);

    void OnReconnect(object sender, RoutedEventArgs e)
    {
        Pane.ReconnectNow();
        Terminal.FocusTerminal();
    }

    void OnCancelReconnect(object sender, RoutedEventArgs e) => Pane.CancelAutoReconnect();

    /// Dragging a pane by its header: onto another pane to split or swap, or onto a tab.
    void OnHeaderDragStarting(UIElement sender, DragStartingEventArgs args)
    {
        args.Data.SetText(PaneDragPayload.Pane(Pane.Id).Text);
        args.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
    }
}
