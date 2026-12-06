using System.ComponentModel;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NetKitty.Logic.Shell;

namespace NetKitty.App.Shell;

/// A session tab in the title bar: the close button at the left, the title, and a glyph at
/// the right that shows the state (a ring while connecting, red after a failure). The chosen
/// tab is the accent tinted into the bar with the title in the accent, as Termius draws it.
public sealed class SessionTabButton : Button
{
    public TabItem Tab { get; }
    public event Action? Selected;
    public event Action? CloseRequested;

    readonly TextBlock title = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly Button close;
    readonly FontIcon glyph = new() { Glyph = "", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    readonly ProgressRing spinner = new() { IsActive = false, Width = 12, Height = 12, Visibility = Visibility.Collapsed };
    bool hovering;

    public SessionTabButton(TabItem tab, string closeHelp)
    {
        Tab = tab;
        Style = (Style)Application.Current.Resources["NkTabButtonStyle"];
        MinWidth = 72;
        MaxWidth = (double)Application.Current.Resources["NkSizeTabMaxWidth"];
        Padding = new Thickness(6, 0, 10, 0);
        title.FontSize = (double)Application.Current.Resources["NkFontTable"];
        title.FontWeight = Microsoft.UI.Text.FontWeights.Medium;

        close = new Button
        {
            Style = (Style)Application.Current.Resources["NkIconButtonStyle"],
            Width = 18,
            Height = 18,
            Content = new FontIcon { Glyph = "", FontSize = 9 },
            IsTabStop = false,
        };
        close.Click += (_, _) => CloseRequested?.Invoke();
        ToolTipService.SetToolTip(close, closeHelp);
        AutomationProperties.SetName(close, "Close Tab");
        AutomationProperties.SetAutomationId(close, "closeTab");

        var grid = new Grid { ColumnSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(title, 1);
        var status = new Grid();
        status.Children.Add(glyph);
        status.Children.Add(spinner);
        Grid.SetColumn(status, 2);
        grid.Children.Add(close);
        grid.Children.Add(title);
        grid.Children.Add(status);
        Content = grid;

        AutomationProperties.SetAutomationId(this, "sessionTab");
        Click += (_, _) => Selected?.Invoke();
        // A middle click closes the tab, as everywhere on Windows.
        AddHandler(PointerPressedEvent, new PointerEventHandler(OnPointerPressed), true);
        PointerEntered += (_, _) => { hovering = true; Paint(); };
        PointerExited += (_, _) => { hovering = false; Paint(); };
        tab.PropertyChanged += OnTabChanged;
        Unloaded += (_, _) => tab.PropertyChanged -= OnTabChanged;
        Loaded += (_, _) => { tab.PropertyChanged -= OnTabChanged; tab.PropertyChanged += OnTabChanged; Paint(); };
        Paint();
    }

    void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsMiddleButtonPressed)
        {
            CloseRequested?.Invoke();
            e.Handled = true;
        }
    }

    void OnTabChanged(object? sender, PropertyChangedEventArgs e) => DispatcherQueue.TryEnqueue(Paint);

    static Brush Brush(string key) => global::NetKitty.App.Shell.ThemeBrushes.Get(key);

    void Paint()
    {
        var selected = Tab.IsSelected;
        title.Text = Tab.DisplayTitle;
        AutomationProperties.SetName(this, Tab.DisplayTitle);
        Background = selected ? Brush("NkAccentSoftBrush") : hovering ? Brush("NkBgSelectedBrush") : Brush("NkBgHoverBrush");
        var text = selected ? Brush("NkAccentPrimaryBrush") : Brush("NkTextPrimaryBrush");
        title.Foreground = text;
        close.Foreground = text;
        close.Opacity = selected ? 0.9 : hovering ? 0.85 : 0.35;

        var (help, failed) = Tab.Status switch
        {
            TabStatus.Connecting => ("Connecting…", false),
            TabStatus.Ended => ("Disconnected", false),
            TabStatus.Failed => ("Failed", true),
            TabStatus.Connected => ("Connected", false),
            _ => ("", false),
        };
        spinner.IsActive = Tab.Status == TabStatus.Connecting;
        spinner.Visibility = spinner.IsActive ? Visibility.Visible : Visibility.Collapsed;
        glyph.Visibility = spinner.IsActive ? Visibility.Collapsed : Visibility.Visible;
        glyph.Glyph = failed ? "" : "";
        glyph.Foreground = failed ? Brush("NkAccentDangerBrush") : selected ? Brush("NkAccentPrimaryBrush") : Brush("NkTextSecondaryBrush");
        glyph.Opacity = Tab.Status == TabStatus.Ended ? 0.6 : 1;
        ToolTipService.SetToolTip(this, help.Length == 0 ? Tab.DisplayTitle : $"{Tab.DisplayTitle} — {help}");
        AutomationProperties.SetItemStatus(this, selected ? (help.Length == 0 ? "Selected" : $"Selected, {help}") : help);
    }
}
