using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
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
            PlayEntrance();
        };
        Unloaded += (_, _) =>
        {
            pane.PropertyChanged -= PaneChanged;
            Watch(null);
            StopPulses();
        };
    }

    const double ColumnWidth = 560;

    /// The column is as wide as the viewport allows, up to 560, and the stage is at least the
    /// viewport's height: with the column centred in it, it sits in the middle at any size.
    void OnScrollerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var padding = Column.Margin.Left + Column.Margin.Right;
        Column.Width = Math.Max(0, Math.Min(ColumnWidth, e.NewSize.Width - padding));
        Stage.MinHeight = e.NewSize.Height;
    }

    /// The question card the same way: 480 at most, centred, narrower in a narrow window
    /// (a capped Stretch would centre it on its content's width and push it right).
    void OnPromptLayerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var padding = PromptCard.Margin.Left + PromptCard.Margin.Right;
        PromptCard.Width = Math.Max(0, Math.Min(480, e.NewSize.Width - padding));
    }

    /// The screen comes in: its rows rise and fade in one after another.
    void PlayEntrance()
    {
        var delay = 0.0;
        foreach (var child in Column.Children)
        {
            if (child.Visibility != Visibility.Visible) continue;
            Motion.Enter(child, rise: 14, ms: 320, delay: delay);
            delay += 50;
        }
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
        Reveal(LogBox, Failed || showLogs);
        Reveal(FailurePanel, Failed);
        FailureText.Text = pane.Failure ?? "";
        StartOverButton.Visibility = Failed ? Visibility.Visible : Visibility.Collapsed;
        EditHostButton.Visibility = Failed && pane.Pool.Vault.Host(pane.HostId) is not null ? Visibility.Visible : Visibility.Collapsed;
        CloseButton.Content = pane.IsConnecting && !Failed ? "Cancel" : "Close";

        DrawRoute();
        DrawSteps(log);
        DrawLog(log);
        DrawPrompt();
    }

    /// Shows or hides a part of the column; a part that appears fades and rises in.
    static void Reveal(UIElement element, bool visible)
    {
        var was = element.Visibility == Visibility.Visible;
        element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible && !was && element.XamlRoot is not null) Motion.Enter(element, rise: 8, ms: 260);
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

    // ---- Steps ----

    /// One step on the line: its circle (with the halo and the ring of the active step), the
    /// glyph and the check that replaces it when done, the label, and the line before it.
    sealed class StepVisual
    {
        public required StackPanel Column;
        public required Grid Dot;
        public required Border Circle;
        public required FontIcon Glyph;
        public required FontIcon Check;
        public required Ellipse Halo;
        public required ProgressRing Ring;
        public required TextBlock Label;
        public Border? LineFill;
        public Screen.StepState? State;
        public Storyboard? Pulse;
    }

    readonly List<StepVisual> stepVisuals = [];
    const double CircleSize = 44;

    void DrawSteps(ConnectionLog log)
    {
        var steps = Screen.StepsFor(log, Failed);
        if (stepVisuals.Count != steps.Count) BuildSteps(steps.Count);
        for (var i = 0; i < steps.Count; i++) ApplyStep(stepVisuals[i], steps[i], i);
    }

    /// The step visuals are made once and then only change state, so that the changes can
    /// animate (a rebuild on every refresh would restart them).
    void BuildSteps(int count)
    {
        StopPulses();
        stepVisuals.Clear();
        StepsGrid.Children.Clear();
        StepsGrid.ColumnDefinitions.Clear();
        for (var i = 0; i < count; i++)
        {
            Border? fill = null;
            if (i > 0)
            {
                StepsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                // The line: a quiet track, and the accent fill that grows over it from the left.
                fill = new Border
                {
                    Height = 2, CornerRadius = new CornerRadius(1), Background = Brush("NkAccentPrimaryBrush"),
                    RenderTransformOrigin = new Windows.Foundation.Point(0, 0.5),
                    RenderTransform = new ScaleTransform { ScaleX = 0 },
                };
                var line = new Grid
                {
                    Height = 2, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6, CircleSize / 2 - 1, 6, 0),
                    Children = { new Border { CornerRadius = new CornerRadius(1), Background = Brush("NkBorderInputBrush") }, fill },
                };
                Grid.SetColumn(line, StepsGrid.ColumnDefinitions.Count - 1);
                StepsGrid.Children.Add(line);
            }
            StepsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var halo = new Ellipse
            {
                Width = CircleSize, Height = CircleSize, Opacity = 0, Fill = Brush("NkAccentPrimaryBrush"),
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5), RenderTransform = new ScaleTransform(),
                IsHitTestVisible = false,
            };
            var glyph = new FontIcon { FontSize = 16, RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5), RenderTransform = new ScaleTransform() };
            var check = new FontIcon
            {
                Glyph = Screen.Glyphs.Check, FontSize = 16, Opacity = 0, Foreground = Brush("NkAccentPrimaryBrush"),
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5), RenderTransform = new ScaleTransform(),
            };
            var circle = new Border
            {
                Width = CircleSize, Height = CircleSize, CornerRadius = new CornerRadius(CircleSize / 2),
                Child = new Grid { Children = { glyph, check } },
            };
            if (Motion.Enabled) circle.BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(280) };
            // The ring of the active step sits just outside the circle and does not take space.
            var ring = new ProgressRing
            {
                Width = CircleSize + 8, Height = CircleSize + 8, Margin = new Thickness(-4), IsActive = false,
                Visibility = Visibility.Collapsed, Foreground = Brush("NkAccentPrimaryBrush"), IsHitTestVisible = false,
            };
            var dot = new Grid
            {
                Width = CircleSize, Height = CircleSize, HorizontalAlignment = HorizontalAlignment.Center,
                RenderTransform = new TranslateTransform(),
                Children = { halo, circle, ring },
            };
            var label = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, FontSize = 13 };
            var column = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, Children = { dot, label } };
            Grid.SetColumn(column, StepsGrid.ColumnDefinitions.Count - 1);
            StepsGrid.Children.Add(column);
            stepVisuals.Add(new StepVisual
            {
                Column = column, Dot = dot, Circle = circle, Glyph = glyph, Check = check, Halo = halo, Ring = ring,
                Label = label, LineFill = fill,
            });
        }
    }

    void ApplyStep(StepVisual v, Screen.Step step, int index)
    {
        var previous = v.State;
        var changed = previous != step.State;
        // The first drawing lands at once; later changes animate.
        var animate = previous is not null && changed;
        v.State = step.State;

        var color = step.State switch
        {
            Screen.StepState.Failed => "NkAccentDangerBrush",
            Screen.StepState.Pending => "NkTextTertiaryBrush",
            _ => "NkAccentPrimaryBrush",
        };
        v.Circle.BorderThickness = new Thickness(step.State is Screen.StepState.Current or Screen.StepState.Failed ? 2 : 1);
        v.Circle.BorderBrush = Brush(color);
        v.Circle.Background = Brush(step.State is Screen.StepState.Pending or Screen.StepState.Failed ? "NkBgSurfaceBrush" : "NkAccentSoftBrush");
        v.Glyph.Glyph = step.Glyph;
        v.Glyph.Foreground = Brush(color);
        v.Label.Text = step.Title;
        v.Label.Foreground = Brush(step.State is Screen.StepState.Pending ? "NkTextTertiaryBrush" : "NkTextPrimaryBrush");
        AutomationProperties.SetAutomationId(v.Column, step.AutomationId);
        AutomationProperties.SetName(v.Column, $"{step.Title}: {step.State}");

        // The line before the step fills when the connection reaches it.
        var filled = step.State is not Screen.StepState.Pending;
        if (v.LineFill?.RenderTransform is ScaleTransform scale && (changed || previous is null))
        {
            if (animate && filled) Motion.Play(Motion.To(scale, "ScaleX", 1, 420, from: 0, ease: EasingMode.EaseInOut));
            else Motion.Play(Motion.To(scale, "ScaleX", filled ? 1 : 0, animate ? 200 : 0));
        }
        // When the line has to fill first, the step lights up as the fill arrives.
        var after = animate && filled && v.LineFill is not null ? 260 : 0;

        // Done: the glyph gives way to a check.
        var done = step.State is Screen.StepState.Done;
        if (changed || previous is null)
        {
            var ms = animate ? 260 : 0;
            var glyphScale = (ScaleTransform)v.Glyph.RenderTransform;
            var checkScale = (ScaleTransform)v.Check.RenderTransform;
            Motion.Play(
                Motion.To(v.Glyph, "Opacity", done ? 0 : 1, ms * 0.7, delay: after),
                Motion.To(glyphScale, "ScaleX", done ? 0.6 : 1, ms, delay: after),
                Motion.To(glyphScale, "ScaleY", done ? 0.6 : 1, ms, delay: after),
                Motion.To(v.Check, "Opacity", done ? 1 : 0, ms, delay: after + (done ? ms * 0.3 : 0)),
                Motion.To(checkScale, "ScaleX", done ? 1 : 0.5, ms + 60, from: done && animate ? 0.5 : null, delay: after + (done ? ms * 0.3 : 0)),
                Motion.To(checkScale, "ScaleY", done ? 1 : 0.5, ms + 60, from: done && animate ? 0.5 : null, delay: after + (done ? ms * 0.3 : 0)));
            if (animate && step.State is Screen.StepState.Failed) Motion.Shake(v.Dot);
        }

        // The active step: the ring turns and a soft halo breathes behind the circle.
        var current = step.State is Screen.StepState.Current;
        var motion = Motion.Enabled;
        v.Ring.IsActive = current && motion;
        v.Ring.Visibility = current && motion ? Visibility.Visible : Visibility.Collapsed;
        if (current && motion && v.Pulse is null) v.Pulse = StartPulse(v.Halo);
        else if (!(current && motion) && v.Pulse is not null)
        {
            v.Pulse.Stop();
            v.Pulse = null;
        }
    }

    static Storyboard StartPulse(Ellipse halo)
    {
        var scale = (ScaleTransform)halo.RenderTransform;
        var board = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
        foreach (var (target, path, from, to) in new (DependencyObject, string, double, double)[]
                 { (scale, "ScaleX", 1, 1.5), (scale, "ScaleY", 1, 1.5), (halo, "Opacity", 0.35, 0) })
        {
            var animation = new DoubleAnimation
            {
                From = from, To = to, Duration = TimeSpan.FromMilliseconds(1600),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, path);
            board.Children.Add(animation);
        }
        board.Begin();
        return board;
    }

    void StopPulses()
    {
        foreach (var v in stepVisuals)
        {
            v.Pulse?.Stop();
            v.Pulse = null;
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
        HidePrompt();
    }

    Storyboard? promptHide;

    void ShowPrompt(string id, Func<IEnumerable<UIElement>> build)
    {
        var appearing = PromptLayer.Visibility != Visibility.Visible || promptHide is not null;
        if (promptHide is not null)
        {
            promptHide.Stop();
            promptHide = null;
        }
        PromptLayer.Visibility = Visibility.Visible;
        if (appearing) Motion.Play(Motion.To(PromptLayer, "Opacity", 1, 200, from: 0));
        if (shownPromptId == id) return; // keep what the user is typing
        shownPromptId = id;
        PromptBody.Children.Clear();
        foreach (var element in build()) PromptBody.Children.Add(element);
        // A new question: the card rises in (and again when one question follows another).
        var card = (CompositeTransform)PromptCard.RenderTransform;
        Motion.Play(
            Motion.To(PromptCard, "Opacity", 1, 260, from: 0, delay: appearing ? 60 : 0),
            Motion.To(card, "TranslateY", 0, 340, from: 18, delay: appearing ? 60 : 0),
            Motion.To(card, "ScaleX", 1, 340, from: 0.97, delay: appearing ? 60 : 0),
            Motion.To(card, "ScaleY", 1, 340, from: 0.97, delay: appearing ? 60 : 0));
    }

    /// The question goes: the card sinks and fades with the shade, then the layer closes.
    void HidePrompt()
    {
        if (PromptLayer.Visibility != Visibility.Visible || promptHide is not null) return;
        void Close()
        {
            promptHide = null;
            PromptLayer.Visibility = Visibility.Collapsed;
            PromptBody.Children.Clear();
        }
        if (!Motion.Enabled || XamlRoot is null)
        {
            Close();
            return;
        }
        var card = (CompositeTransform)PromptCard.RenderTransform;
        var board = Motion.Play(
            Motion.To(PromptLayer, "Opacity", 0, 180, ease: EasingMode.EaseIn),
            Motion.To(card, "TranslateY", 10, 180, ease: EasingMode.EaseIn));
        promptHide = board;
        board.Completed += (_, _) => { if (ReferenceEquals(promptHide, board)) Close(); };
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
        DispatcherQueue.TryEnqueue(() => global::NetKitty.App.Shell.LiveMode.Focus(trust));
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
        DispatcherQueue.TryEnqueue(() => global::NetKitty.App.Shell.LiveMode.Focus(focus));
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
