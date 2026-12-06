using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NetKitty.Logic.Terminal;
using Windows.ApplicationModel.DataTransfer;

namespace NetKitty.App.Terminal;

/// Share Session and Join Shared Session, as the Mac's MultiplayerViews: the options before
/// sharing, the live share (link, who watches, who may type) and joining by link or offer.
static class MultiplayerDialogs
{
    static TerminalHub Hub => App.Model.Terminal;

    static Brush Res(string key) => global::NetKitty.App.Shell.ThemeBrushes.Get(key);

    static TextBlock Note(string text, bool secondary = true) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12,
        Foreground = Res(secondary ? "NkTextSecondaryBrush" : "NkTextPrimaryBrush"),
    };

    /// Share Session… on a pane: the options, or the live share when it is already shared.
    public static async Task ShowShare(XamlRoot root, TerminalSessionModel pane)
    {
        if (Hub.Multiplayer.ShareFor(pane.Id) is { IsOver: false } running)
        {
            await ShowLive(root, running);
            return;
        }
        Hub.Multiplayer.Forget(pane.Id);
        if (Hub.Multiplayer.Backend is not { } backend || App.Model.Status?.SignedIn != true)
        {
            await NetKitty.App.Shell.Dialogs.Inform(root, "Share Session", MultiplayerText.NotShareableReason(false, false));
            return;
        }
        var form = new ShareOptionsForm();
        var body = new StackPanel { Spacing = 12, MinWidth = 380 };
        body.Children.Add(Note(MultiplayerText.ShareSubtitle(pane.Title), secondary: false));
        var link = new ToggleSwitch { Header = "Make a link", IsOn = form.AllowLink };
        AutomationProperties.SetAutomationId(link, "shareAllowLink");
        link.Toggled += (_, _) => form.AllowLink = link.IsOn;
        body.Children.Add(link);
        body.Children.Add(Note(MultiplayerText.LinkWarning));
        var expiry = new ComboBox { Header = "Ends after", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var choice in ShareChoiceText.AllExpiries) expiry.Items.Add(choice.Title());
        expiry.SelectedIndex = Array.IndexOf(ShareChoiceText.AllExpiries, form.Expiry);
        expiry.SelectionChanged += (_, _) => form.Expiry = ShareChoiceText.AllExpiries[Math.Max(0, expiry.SelectedIndex)];
        AutomationProperties.SetAutomationId(expiry, "shareExpiry");
        body.Children.Add(expiry);
        var typing = new ComboBox { Header = "Who may type", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var choice in ShareChoiceText.AllTyping) typing.Items.Add(choice.Title());
        typing.SelectedIndex = Array.IndexOf(ShareChoiceText.AllTyping, form.Typing);
        var typingDetail = Note(form.Typing.Detail());
        typing.SelectionChanged += (_, _) =>
        {
            form.Typing = ShareChoiceText.AllTyping[Math.Max(0, typing.SelectedIndex)];
            typingDetail.Text = form.Typing.Detail();
        };
        AutomationProperties.SetAutomationId(typing, "shareTyping");
        body.Children.Add(typing);
        body.Children.Add(typingDetail);
        var members = new StackPanel { Spacing = 4 };
        body.Children.Add(members);
        body.Children.Add(Note(MultiplayerText.ViewersSeeEverything));
        var error = Note("");
        error.Foreground = Res("NkAccentDangerBrush");
        body.Children.Add(error);

        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = "Share Session", Content = new ScrollViewer { Content = body, MaxHeight = 520 },
            PrimaryButtonText = "Start Sharing", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
        };
        form.PropertyChanged += (_, _) =>
        {
            dialog.IsPrimaryButtonEnabled = form.CanStart;
            error.Text = form.CanStart ? "" : MultiplayerText.NobodyCanJoin;
        };
        _ = LoadMembers();
        async Task LoadMembers()
        {
            await form.LoadMembers(backend, App.Model.Status?.AccountId);
            if (form.Members.Count == 0) return;
            members.Children.Add(new TextBlock { Text = "Offer it to team members", FontWeight = FontWeights.Medium });
            foreach (var member in form.Members)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                var offered = new CheckBox { Content = member.Email, IsChecked = member.IsOffered };
                offered.Checked += (_, _) => member.IsOffered = true;
                offered.Unchecked += (_, _) => member.IsOffered = false;
                var canType = new CheckBox { Content = "May type", IsChecked = member.CanType, Visibility = member.ShowsCanType ? Visibility.Visible : Visibility.Collapsed };
                canType.Checked += (_, _) => member.CanType = true;
                canType.Unchecked += (_, _) => member.CanType = false;
                member.PropertyChanged += (_, _) => canType.Visibility = member.ShowsCanType ? Visibility.Visible : Visibility.Collapsed;
                row.Children.Add(offered);
                row.Children.Add(canType);
                members.Children.Add(row);
            }
        }
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        MultiplayerShare share;
        try { share = await Hub.StartSharing(pane, form.Settings); }
        catch (Exception failure)
        {
            await NetKitty.App.Shell.Dialogs.Inform(root, "Can’t share this session", MultiplayerText.Failure(failure));
            return;
        }
        await ShowLive(root, share);
    }

    /// The live share: its link, who is watching, and who may type.
    public static async Task ShowLive(XamlRoot root, MultiplayerShare share)
    {
        var body = new StackPanel { Spacing = 12, MinWidth = 380 };
        var status = Note("");
        body.Children.Add(status);
        var linkRow = new Grid { ColumnSpacing = 8 };
        linkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        linkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var link = new TextBox { IsReadOnly = true, Header = "Link" };
        AutomationProperties.SetAutomationId(link, "shareLink");
        var copy = new Button { Content = "Copy", VerticalAlignment = VerticalAlignment.Bottom };
        AutomationProperties.SetAutomationId(copy, "copyShareLink");
        copy.Click += (_, _) =>
        {
            if (share.Link is not { } text) return;
            var package = new DataPackage();
            package.SetText(text);
            try { Clipboard.SetContent(package); } catch (Exception) { }
        };
        Grid.SetColumn(copy, 1);
        linkRow.Children.Add(link);
        linkRow.Children.Add(copy);
        body.Children.Add(linkRow);
        var input = new ToggleSwitch { Header = "Let viewers type" };
        AutomationProperties.SetAutomationId(input, "shareInputAllowed");
        input.Toggled += (_, _) => { if (input.IsOn != share.InputAllowed) share.SetInputAllowed(input.IsOn); };
        var inputDetail = Note("");
        body.Children.Add(input);
        body.Children.Add(inputDetail);
        var watchingTitle = new TextBlock { FontWeight = FontWeights.Medium };
        var watching = new StackPanel { Spacing = 4 };
        body.Children.Add(watchingTitle);
        body.Children.Add(watching);

        void Draw()
        {
            status.Text = share.State switch
            {
                ShareState.Starting => "Starting…",
                ShareState.Live => share.ExpiresAt is { } ends ? $"Live until {ends.ToLocalTime():t}" : "Live",
                _ => share.EndMessage ?? "The share has ended.",
            };
            link.Text = share.Link ?? "";
            linkRow.Visibility = share.Link is null || share.IsOver ? Visibility.Collapsed : Visibility.Visible;
            input.IsOn = share.InputAllowed;
            input.IsEnabled = share.IsLive;
            inputDetail.Text = share.InputAllowedDetail;
            watchingTitle.Text = share.WatchingTitle;
            watching.Children.Clear();
            if (share.Participants.Count == 0) watching.Children.Add(Note("Nobody yet."));
            foreach (var viewer in share.Participants)
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new TextBlock { Text = viewer.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                var canType = new CheckBox { Content = "May type", IsChecked = viewer.CanType, IsEnabled = share.IsLive };
                canType.Checked += (_, _) => share.SetCanType(viewer.Id, true);
                canType.Unchecked += (_, _) => share.SetCanType(viewer.Id, false);
                Grid.SetColumn(canType, 1);
                row.Children.Add(canType);
                var kick = new Button { Content = "Remove", IsEnabled = share.IsLive };
                kick.Click += (_, _) => share.Kick(viewer.Id);
                Grid.SetColumn(kick, 2);
                row.Children.Add(kick);
                AutomationProperties.SetName(row, viewer.Name);
                watching.Children.Add(row);
            }
        }

        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = "Sharing " + share.Title, Content = new ScrollViewer { Content = body, MaxHeight = 520 },
            PrimaryButtonText = share.IsOver ? "" : "Stop Sharing", CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
        };
        void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e) =>
            dialog.DispatcherQueue.TryEnqueue(() =>
            {
                Draw();
                if (share.IsOver) dialog.PrimaryButtonText = "";
            });
        share.PropertyChanged += Changed;
        Draw();
        var result = await dialog.ShowAsync();
        share.PropertyChanged -= Changed;
        if (result == ContentDialogResult.Primary) share.Stop();
    }

    /// Join Shared Session…: a link from someone, or a session offered to this account.
    public static async Task ShowJoin(XamlRoot root)
    {
        if (App.Model.Status?.SignedIn != true)
        {
            await NetKitty.App.Shell.Dialogs.Inform(root, "Join Shared Session", MultiplayerText.JoinNeedsSignIn);
            return;
        }
        var join = Hub.MakeJoin();
        var body = new StackPanel { Spacing = 12, MinWidth = 380 };
        var link = new TextBox { Header = "Session link", PlaceholderText = "https://…/terminal-share#…", IsSpellCheckEnabled = false };
        AutomationProperties.SetAutomationId(link, "joinLink");
        var hint = Note("");
        var error = Note("");
        error.Foreground = Res("NkAccentDangerBrush");
        var offered = new StackPanel { Spacing = 4 };
        body.Children.Add(link);
        body.Children.Add(hint);
        body.Children.Add(offered);
        body.Children.Add(error);
        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = "Join Shared Session", Content = body,
            PrimaryButtonText = "Join", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        link.TextChanged += (_, _) =>
        {
            join.Link = link.Text.Trim();
            hint.Text = join.LinkHint ?? "";
            dialog.IsPrimaryButtonEnabled = join.IsLink;
        };
        join.Close += () => dialog.Hide();
        join.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(JoinSessionModel.Error)) error.Text = join.Error ?? "";
            if (e.PropertyName != nameof(JoinSessionModel.Offered)) return;
            offered.Children.Clear();
            if (join.Offered.Count > 0) offered.Children.Add(new TextBlock { Text = "Offered to you", FontWeight = FontWeights.Medium });
            foreach (var share in join.Offered)
            {
                var button = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
                button.Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = share.OwnerOnline ? "Live now" : "Owner offline" },
                        Note(JoinSessionModel.OfferedDetail(share)),
                    },
                };
                button.IsEnabled = share.OwnerOnline;
                button.Click += (_, _) => join.JoinOfferedCommand.Execute(share);
                offered.Children.Add(button);
            }
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            join.JoinLinkCommand.Execute(null);
            if (join.Error is not null) args.Cancel = true;
        };
        _ = join.Load();
        await dialog.ShowAsync();
    }
}
