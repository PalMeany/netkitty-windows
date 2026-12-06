using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Terminal;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Screen = NetKitty.Logic.Terminal.ConnectionScreen;

namespace NetKitty.App.Terminal;

/// The connecting screen of one pane. It shows while the pane connects or has failed, and
/// asks the connection's questions inline: a new host key, a password or 2FA answers, and
/// the review of a changed key.
public sealed partial class ConnectionView : UserControl
{
    readonly TerminalSessionModel pane;
    readonly TerminalHub hub;
    ManagedConnection? watched;
    bool showLogs;
    string? shownPromptId;
    string? keyError;

    /// Close in the screen: the pane (or tab) goes.
    public event Action? CloseRequested;

    public ConnectionView(TerminalSessionModel pane, TerminalHub hub)
    {
        this.pane = pane;
        this.hub = hub;
        InitializeComponent();
        Loaded += (_, _) =>
        {
            pane.PropertyChanged += PaneChanged;
            Watch(pane.Connection);
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            pane.PropertyChanged -= PaneChanged;
            Watch(null);
        };
    }

    void PaneChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TerminalSessionModel.Connection)) Watch(pane.Connection);
        Refresh();
    }

    void Watch(ManagedConnection? connection)
    {
        if (watched is not null) watched.PropertyChanged -= ConnectionChanged;
        watched = connection;
        if (connection is not null) connection.PropertyChanged += ConnectionChanged;
    }

    void ConnectionChanged(object? sender, PropertyChangedEventArgs e) => Refresh();

    Brush Brush(string key) => global::NetKitty.App.Shell.ThemeBrushes.Get(key);

    bool Failed => pane.Failure is not null;

    void Refresh()
    {
        var log = pane.CurrentLog;
        HostTitle.Text = pane.HostLabel;
        HostSubtitle.Text = Screen.Subtitle(pane);
        BadgeText.Text = Screen.Initial(pane.HostLabel);

        LogsButton.Content = Failed ? "Copy logs" : showLogs ? "Hide logs" : "Show logs";
        LogBox.Visibility = Failed || showLogs ? Visibility.Visible : Visibility.Collapsed;
        FailurePanel.Visibility = Failed ? Visibility.Visible : Visibility.Collapsed;
        FailureText.Text = pane.Failure ?? "";
        StartOverButton.Visibility = Failed ? Visibility.Visible : Visibility.Collapsed;
        EditHostButton.Visibility = Failed && pane.Pool.Vault.Host(pane.HostId) is not null ? Visibility.Visible : Visibility.Collapsed;
        CloseButton.Content = pane.IsConnecting && !Failed ? "Cancel" : "Close";

        DrawRoute();
        DrawSteps(log);
        DrawLog(log);
        DrawPrompt();
    }

    void DrawRoute()
    {
        RoutePanel.Children.Clear();
        var route = pane.Connection?.Route;
        if (route is null || route.IsDirect)
        {
            RoutePanel.Visibility = Visibility.Collapsed;
            return;
        }
        RoutePanel.Visibility = Visibility.Visible;
        void Chip(string glyph, string text, bool failed)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 12 });
            row.Children.Add(new TextBlock { Text = text, FontSize = 12 });
            RoutePanel.Children.Add(new Border
            {
                Child = row,
                Padding = new Thickness(8, 3, 8, 3),
                CornerRadius = new CornerRadius(6),
                Background = Brush(failed ? "NkAccentSoftBrush" : "NkBgSurfaceBrush"),
                BorderBrush = Brush(failed ? "NkAccentDangerBrush" : "NkBorderSubtleBrush"),
                BorderThickness = new Thickness(1),
            });
        }
        var failedAt = pane.Connection?.FailedAt;
        if (route.Proxy is { } proxy) Chip(Screen.Glyphs.Shield, $"{proxy.Kind} {proxy.Host}:{proxy.Port}", failedAt is ConnectionRoute.Point.Proxy);
        for (var i = 0; i < route.Hops.Count; i++)
            Chip(Screen.Glyphs.Route, route.Hops[i].Label, failedAt is ConnectionRoute.Point.Jump j && j.Index == i);
        Chip(Screen.Glyphs.Terminal, pane.HostLabel, failedAt is ConnectionRoute.Point.Destination);
        if (route.Problem is { } problem)
            RoutePanel.Children.Add(new TextBlock { Text = problem, Foreground = Brush("NkAccentWarningBrush"), TextWrapping = TextWrapping.Wrap });
    }

    void DrawSteps(ConnectionLog log)
    {
        StepsGrid.Children.Clear();
        StepsGrid.ColumnDefinitions.Clear();
        var steps = Screen.StepsFor(log, Failed);
        for (var i = 0; i < steps.Count; i++)
        {
            if (i > 0)
            {
                StepsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var line = new Border
                {
                    Height = 2,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(4, 21, 4, 0),
                    Background = Brush(steps[i].State is Screen.StepState.Pending ? "NkBorderInputBrush" : "NkAccentPrimaryBrush"),
                };
                Grid.SetColumn(line, StepsGrid.ColumnDefinitions.Count - 1);
                StepsGrid.Children.Add(line);
            }
            StepsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var step = steps[i];
            var color = step.State switch
            {
                Screen.StepState.Failed => "NkAccentDangerBrush",
                Screen.StepState.Pending => "NkTextTertiaryBrush",
                _ => "NkAccentPrimaryBrush",
            };
            var circle = new Border
            {
                Width = 44, Height = 44, CornerRadius = new CornerRadius(22),
                BorderThickness = new Thickness(step.State is Screen.StepState.Current or Screen.StepState.Failed ? 2 : 1),
                BorderBrush = Brush(color),
                Background = Brush(step.State is Screen.StepState.Pending ? "NkBgSurfaceBrush" : "NkAccentSoftBrush"),
                Child = new FontIcon { Glyph = step.Glyph, FontSize = 16, Foreground = Brush(color) },
            };
            var column = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            column.Children.Add(circle);
            column.Children.Add(new TextBlock
            {
                Text = step.Title, HorizontalAlignment = HorizontalAlignment.Center, FontSize = 13,
                Foreground = Brush(step.State is Screen.StepState.Pending ? "NkTextTertiaryBrush" : "NkTextPrimaryBrush"),
            });
            AutomationProperties.SetAutomationId(column, step.AutomationId);
            AutomationProperties.SetName(column, $"{step.Title}: {step.State}");
            Grid.SetColumn(column, StepsGrid.ColumnDefinitions.Count - 1);
            StepsGrid.Children.Add(column);
        }
    }

    void DrawLog(ConnectionLog log)
    {
        LogLines.Children.Clear();
        if (LogBox.Visibility != Visibility.Visible) return;
        var mono = (FontFamily)Application.Current.Resources["NkFontMono"];
        foreach (var entry in log.Entries)
        {
            var color = entry.Kind switch
            {
                ConnectionLog.Kind.Failure => "NkAccentDangerBrush",
                ConnectionLog.Kind.Warning or ConnectionLog.Kind.Waiting => "NkAccentWarningBrush",
                ConnectionLog.Kind.Success => "NkAccentSuccessBrush",
                _ => "NkTextTertiaryBrush",
            };
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new FontIcon { Glyph = Screen.LogGlyph(entry.Kind), FontSize = 12, Foreground = Brush(color), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) });
            var time = new TextBlock { Text = Screen.Time(entry), FontFamily = mono, FontSize = 13, Foreground = Brush("NkTextTertiaryBrush") };
            Grid.SetColumn(time, 1);
            row.Children.Add(time);
            var text = new TextBlock
            {
                Text = entry.Text, FontFamily = mono, FontSize = 13, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
                Foreground = Brush(entry.Kind == ConnectionLog.Kind.Failure ? "NkAccentDangerBrush" : "NkTextPrimaryBrush"),
            };
            Grid.SetColumn(text, 2);
            row.Children.Add(text);
            LogLines.Children.Add(row);
        }
    }

    // ---- Questions ----

    void DrawPrompt()
    {
        var connection = pane.Connection;
        // A changed key is reviewed here, with no way to connect anyway.
        if (connection?.State is ConnectionState.Failed { Problem: ConnectionProblem.HostKeyChanged changed })
        {
            ShowPrompt("changed:" + changed.Presented.FingerprintSha256 + keyError, () => ChangedKeyCard(changed));
            return;
        }
        // Only the pane that presents the connection asks; another pane on the host waits.
        if (connection?.Prompt is { } prompt && connection.Presenter == pane.Id)
        {
            ShowPrompt(prompt.Id, () => prompt switch
            {
                ConnectionPrompt.NewHostKey key => NewKeyCard(connection, key.Key),
                ConnectionPrompt.Auth auth => AuthCard(connection, auth.Request),
                _ => [],
            });
            return;
        }
        shownPromptId = null;
        PromptLayer.Visibility = Visibility.Collapsed;
        PromptBody.Children.Clear();
    }

    void ShowPrompt(string id, Func<IEnumerable<UIElement>> build)
    {
        PromptLayer.Visibility = Visibility.Visible;
        if (shownPromptId == id) return; // keep what the user is typing
        shownPromptId = id;
        PromptBody.Children.Clear();
        foreach (var element in build()) PromptBody.Children.Add(element);
    }

    UIElement Heading(string glyph, string title, string subtitle, string? hop, string badge = "NkIconGroupBrush")
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new Border
        {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(8), Background = Brush(badge),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new FontIcon { Glyph = glyph, FontSize = 16, Foreground = Brush("NkTextOnAccentBrush") },
        });
        var text = new StackPanel { Spacing = 2 };
        if (hop is not null)
        {
            var hopRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            hopRow.Children.Add(new FontIcon { Glyph = Screen.Glyphs.Route, FontSize = 12, Foreground = Brush("NkAccentPrimaryBrush") });
            hopRow.Children.Add(new TextBlock { Text = hop, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Brush("NkAccentPrimaryBrush") });
            AutomationProperties.SetAutomationId(hopRow, "promptHop");
            text.Children.Add(hopRow);
        }
        text.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        text.Children.Add(new TextBlock { Text = subtitle, FontSize = 13, Foreground = Brush("NkTextSecondaryBrush"), TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        return grid;
    }

    UIElement Fingerprint(string title, string fingerprint) => new Border
    {
        Padding = new Thickness(12), CornerRadius = new CornerRadius(8),
        BorderBrush = Brush("NkBorderInputBrush"), BorderThickness = new Thickness(1),
        Child = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = title, FontSize = 13, Foreground = Brush("NkTextSecondaryBrush") },
                new TextBlock
                {
                    Text = fingerprint, FontFamily = (FontFamily)Application.Current.Resources["NkFontMono"], FontSize = 13,
                    IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap,
                },
            },
        },
    };

    static Grid Buttons(Button cancel, Button go)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(cancel);
        Grid.SetColumn(go, 2);
        grid.Children.Add(go);
        return grid;
    }

    static Button MakeButton(string text, string id, bool accent, RoutedEventHandler click)
    {
        var button = new Button { Content = text };
        if (accent) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        AutomationProperties.SetAutomationId(button, id);
        button.Click += click;
        return button;
    }

    IEnumerable<UIElement> NewKeyCard(ManagedConnection connection, PresentedHostKey key)
    {
        yield return Heading(Screen.Glyphs.Key, Screen.NewHostTitle, Screen.Place(key.Host, key.Port), connection.AskerName(key.JumpIndex));
        yield return new TextBlock { Text = Screen.NewHostBody, TextWrapping = TextWrapping.Wrap };
        yield return Fingerprint(key.Algorithm, key.FingerprintSha256);
        var trust = MakeButton("Trust and Connect", "trustHostKey", true, (_, _) => connection.AnswerHostKey(true));
        var cancel = MakeButton("Don’t Connect", "rejectHostKey", false, (_, _) => connection.AnswerHostKey(false));
        yield return Buttons(cancel, trust);
        DispatcherQueue.TryEnqueue(() => trust.Focus(FocusState.Programmatic));
    }

    IEnumerable<UIElement> AuthCard(ManagedConnection connection, AuthPromptRequest request)
    {
        yield return Heading(Screen.Glyphs.Lock, "Sign in", Screen.AuthTarget(request), connection.AskerName(request.JumpIndex));
        var (name, instructions) = Screen.ServerText(request);
        if (name is not null || instructions is not null)
        {
            var box = new StackPanel { Spacing = 4 };
            var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            label.Children.Add(new FontIcon { Glyph = Screen.Glyphs.Server, FontSize = 12, Foreground = Brush("NkTextSecondaryBrush") });
            label.Children.Add(new TextBlock { Text = Screen.ServerTextLabel, FontSize = 12, Foreground = Brush("NkTextSecondaryBrush") });
            box.Children.Add(label);
            if (name is not null) box.Children.Add(new TextBlock { Text = name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            if (instructions is not null) box.Children.Add(new TextBlock { Text = instructions, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            var border = new Border
            {
                Child = new ScrollViewer { Content = box, MaxHeight = 160 }, Padding = new Thickness(10),
                CornerRadius = new CornerRadius(8), BorderBrush = Brush("NkBorderInputBrush"), BorderThickness = new Thickness(1),
            };
            AutomationProperties.SetAutomationId(border, "serverText");
            yield return border;
        }
        if (request.Kind == AuthPromptKind.KeyboardInteractive && request.Fields.Length > 0)
            yield return new TextBlock { Text = Screen.ServerQuestionsLabel, FontSize = 12, Foreground = Brush("NkTextSecondaryBrush") };

        // Answers live only in these boxes and go straight to the core.
        var inputs = new List<Func<string>>();
        Control? first = null;
        Button? go = null;
        void Submit() => Answer(connection, new AuthPromptResponse.Answers(inputs.Select(read => read()).ToArray()));
        for (var i = 0; i < request.Fields.Length; i++)
        {
            var field = request.Fields[i];
            var label = new TextBlock { Text = Screen.FieldLabel(request, field), FontSize = 13, Foreground = Brush("NkTextSecondaryBrush") };
            Control box;
            if (field.Echo)
            {
                var text = new TextBox { IsSpellCheckEnabled = false, IsTextPredictionEnabled = false };
                inputs.Add(() => text.Text);
                box = text;
            }
            else
            {
                var secret = new PasswordBox();
                inputs.Add(() => secret.Password);
                box = secret;
            }
            AutomationProperties.SetAutomationId(box, $"authField{i}");
            AutomationProperties.SetName(box, label.Text);
            var last = i == request.Fields.Length - 1;
            box.KeyDown += (_, e) =>
            {
                if (e.Key != VirtualKey.Enter) return;
                e.Handled = true;
                if (last) Submit(); else FocusManager.TryMoveFocus(FocusNavigationDirection.Next);
            };
            first ??= box;
            yield return new StackPanel { Spacing = 4, Children = { label, box } };
        }
        if (request.Fields.Length == 0) yield return new TextBlock { Text = Screen.NothingToAsk, TextWrapping = TextWrapping.Wrap };
        go = MakeButton("Continue", "authContinue", true, (_, _) => Submit());
        var cancel = MakeButton("Cancel", "authCancel", false, (_, _) => Answer(connection, new AuthPromptResponse.Cancelled()));
        yield return Buttons(cancel, go);
        var focus = (Control?)first ?? go;
        DispatcherQueue.TryEnqueue(() => focus.Focus(FocusState.Programmatic));
    }

    void Answer(ManagedConnection connection, AuthPromptResponse response)
    {
        shownPromptId = null;
        PromptBody.Children.Clear(); // the answers go with the boxes
        connection.AnswerAuth(response);
    }

    IEnumerable<UIElement> ChangedKeyCard(ConnectionProblem.HostKeyChanged changed)
    {
        yield return Heading(Screen.Glyphs.Shield, Screen.ChangedTitle, Screen.Place(changed.Host, changed.Port), null, "NkAccentDangerBrush");
        yield return new TextBlock { Text = Screen.ChangedBody, TextWrapping = TextWrapping.Wrap };
        foreach (var fingerprint in changed.Trusted) yield return Fingerprint("Trusted key", fingerprint);
        yield return Fingerprint($"Key presented now ({changed.Presented.Algorithm})", changed.Presented.FingerprintSha256);
        yield return new TextBlock { Text = Screen.ChangedAdvice, TextWrapping = TextWrapping.Wrap, Foreground = Brush("NkTextSecondaryBrush") };
        if (keyError is not null) yield return new TextBlock { Text = keyError, Foreground = Brush("NkAccentDangerBrush"), TextWrapping = TextWrapping.Wrap };
        var replace = MakeButton("Replace Trusted Key…", "replaceHostKey", false, async (sender, _) =>
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Replace the trusted key?",
                Content = Screen.ReplaceConfirm,
                PrimaryButtonText = "Replace Key and Connect",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            keyError = hub.ReplaceKeyAndReconnect(pane);
            shownPromptId = null;
            Refresh();
        });
        replace.Foreground = Brush("NkAccentDangerBrush");
        var close = MakeButton("Close", "hostKeyClose", false, (_, _) => CloseRequested?.Invoke());
        yield return Buttons(replace, close);
    }

    // ---- Buttons ----

    void OnLogsButton(object sender, RoutedEventArgs e)
    {
        if (Failed)
        {
            var package = new DataPackage();
            package.SetText(pane.CurrentLog.PlainText());
            try { Clipboard.SetContent(package); } catch (Exception) { }
            return;
        }
        showLogs = !showLogs;
        Refresh();
    }

    void OnClose(object sender, RoutedEventArgs e)
    {
        if (pane.IsConnecting && !Failed)
        {
            pane.CancelConnecting();
            return;
        }
        CloseRequested?.Invoke();
    }

    void OnStartOver(object sender, RoutedEventArgs e) => _ = pane.Start();

    void OnEditHost(object sender, RoutedEventArgs e) => hub.RequestEditHost(pane.HostId);
}
