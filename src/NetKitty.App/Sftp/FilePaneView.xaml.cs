using System.ComponentModel;
using System.Diagnostics;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using NetKitty.Logic.Sftp;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;

namespace NetKitty.App.Sftp;

/// One pane of the SFTP tab. Everything it does goes through `Model` (the pane) and `Tab`
/// (the other pane, transfers, hosts); this file only wires controls to them.
public sealed partial class FilePaneView : UserControl
{
    public SftpTabModel Tab { get; }
    public FilePaneModel Model { get; }

    /// The pane a row drag started in, while it lasts. A drop on the same pane does nothing.
    static Guid? draggingFrom;
    bool restoringSelection;

    public FilePaneView(SftpTabModel tab, FilePaneModel model)
    {
        Tab = tab;
        Model = model;
        InitializeComponent();
        AutomationProperties.SetAutomationId(ActionsButton, model.IsLocal ? "localActions" : "sftpActions");
        AutomationProperties.SetAutomationId(Table, model.IsLocal ? "localTable" : "sftpTable");
        AutomationProperties.SetName(Table, model.IsLocal ? "Files on this PC" : "Files on " + model.Title);
        SftpUi.NameRows<FileEntry>(Table, entry => entry.DisplayName);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        Model.PropertyChanged += OnModelChanged;
        BuildCrumbs();
        ShowConnectionState();
        // The first look at the pane lists its folder; nothing reads it before.
        if (!Model.HasStarted) _ = Model.StartAsync();
    }

    void OnUnloaded(object sender, RoutedEventArgs e) => Model.PropertyChanged -= OnModelChanged;

    void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(FilePaneModel.VisibleCrumbs):
                BuildCrumbs();
                break;
            case nameof(FilePaneModel.Rows):
                // The list is new; select again what was selected, by identity.
                DispatcherQueue.TryEnqueue(RestoreSelection);
                break;
            case nameof(FilePaneModel.ErrorMessage) when Model.ErrorMessage is { } message:
                Model.ErrorMessage = null;
                if (XamlRoot is { } root) _ = SftpDialogs.Alert(root, message);
                break;
            case nameof(FilePaneModel.Phase):
                ShowConnectionState();
                break;
            case nameof(FilePaneModel.Filter) when Model.Filter.Length == 0 && !ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), FilterBox):
                ShowFilterBox(false);
                break;
        }
    }

    void ShowConnectionState() => ConnectionState.Text = Model.Phase switch
    {
        PanePhase.Connecting => "Connecting…",
        PanePhase.Failed => "Could not connect",
        PanePhase.Closed => "Disconnected",
        _ => "",
    };

    // Selection

    void OnTableSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (restoringSelection) return;
        Model.Selection = Table.SelectedItems.OfType<FileEntry>().ToList();
    }

    void RestoreSelection()
    {
        var wanted = Model.Selection.Select(entry => entry.RowId).ToHashSet();
        restoringSelection = true;
        try
        {
            Table.SelectedItems.Clear();
            foreach (var row in Model.Rows)
                if (wanted.Contains(row.RowId)) Table.SelectedItems.Add(row);
        }
        finally
        {
            restoringSelection = false;
        }
    }

    /// A right click on a row that isn't selected selects it alone, as Explorer does.
    void OnTableRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is FileEntry entry && !Table.SelectedItems.Contains(entry))
        {
            Table.SelectedItems.Clear();
            Table.SelectedItem = entry;
        }
    }

    IReadOnlyList<FileEntry> Selected => Model.Selection;

    /// A resource of this view, or else of the app (the tokens and brushes).
    object Res(string key) => Resources.TryGetValue(key, out var value) ? value
        : key.EndsWith("Brush", StringComparison.Ordinal) ? global::NetKitty.App.Shell.ThemeBrushes.Get(key) : Application.Current.Resources[key];

    // Path bar

    void BuildCrumbs()
    {
        Crumbs.Children.Clear();
        var crumbs = Model.VisibleCrumbs;
        for (var i = 0; i < crumbs.Count; i++)
        {
            var crumb = crumbs[i];
            if (i > 0)
            {
                Crumbs.Children.Add(new FontIcon
                {
                    Glyph = SftpUi.ChevronGlyph,
                    FontSize = 9,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Res("NkTextTertiaryBrush"),
                });
            }
            var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            label.Children.Add(new FontIcon
            {
                Glyph = crumb.Path.Length == 0 && Model.Style == PathStyle.Windows ? SftpUi.LaptopGlyph : SftpUi.FolderGlyph,
                FontSize = 14,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Res("NkAccentPrimaryBrush"),
            });
            label.Children.Add(new TextBlock
            {
                Text = UntrustedText.Visible(crumb.Name),
                FontSize = (double)Res("NkFontBody"),
                VerticalAlignment = VerticalAlignment.Center,
            });
            var button = new Button
            {
                Content = label,
                Style = (Style)Res("PaneTextButton"),
                Padding = new Thickness(5, 2, 5, 2),
            };
            AutomationProperties.SetAutomationId(button, $"sftpCrumb{i}");
            AutomationProperties.SetName(button, crumb.Name);
            var path = crumb.Path;
            button.Click += (_, _) => _ = Model.NavigateAsync(path);
            Crumbs.Children.Add(button);
        }
        // The folder at the end is the one that matters; keep it in view.
        DispatcherQueue.TryEnqueue(() => CrumbScroller.ChangeView(CrumbScroller.ScrollableWidth, null, null, true));
    }

    void OnBackClick(object sender, RoutedEventArgs e) => _ = Model.GoBackAsync();
    void OnForwardClick(object sender, RoutedEventArgs e) => _ = Model.GoForwardAsync();

    // Sorting and filtering

    void SortBy(FileColumn column) => Model.Sort = Model.Sort.Toggled(column);
    void OnSortName(object sender, RoutedEventArgs e) => SortBy(FileColumn.Name);
    void OnSortModified(object sender, RoutedEventArgs e) => SortBy(FileColumn.Modified);
    void OnSortSize(object sender, RoutedEventArgs e) => SortBy(FileColumn.Size);
    void OnSortKind(object sender, RoutedEventArgs e) => SortBy(FileColumn.Kind);

    void ShowFilterBox(bool show)
    {
        FilterBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        FilterButton.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        if (show) DispatcherQueue.TryEnqueue(() => FilterBox.Focus(FocusState.Programmatic));
    }

    void OnFilterClick(object sender, RoutedEventArgs e) => ShowFilterBox(true);

    void OnFilterKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        Model.Filter = "";
        ShowFilterBox(false);
        Table.Focus(FocusState.Keyboard);
        e.Handled = true;
    }

    void OnFilterLostFocus(object sender, RoutedEventArgs e)
    {
        if (Model.Filter.Length == 0) ShowFilterBox(false);
    }

    void OnClearFilter(object sender, RoutedEventArgs e)
    {
        Model.Filter = "";
        ShowFilterBox(false);
    }

    // Opening

    async void OnTableDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is FileEntry entry) await Open(entry);
    }

    async Task Open(FileEntry entry)
    {
        if (await Model.OpenAsync(entry)) return;
        // A file on this PC opens in its app, as from Explorer. A remote one stays put.
        if (Model.IsLocal && entry.Kind == FileEntryKind.File && !entry.UnsafeName)
        {
            try { Process.Start(new ProcessStartInfo(entry.Path) { UseShellExecute = true }); }
            catch (Exception error) { Model.ErrorMessage = error.Message; }
        }
    }

    static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    async void OnTableKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter when Table.SelectedItem is FileEntry entry:
                e.Handled = true;
                await Open(entry);
                break;
            case VirtualKey.Back:
                e.Handled = true;
                await Model.GoUpAsync();
                break;
            case VirtualKey.Delete when Selected.Count > 0:
                e.Handled = true;
                await Delete(Selected);
                break;
            case VirtualKey.F2 when Selected.Count == 1:
                e.Handled = true;
                await Rename(Selected[0]);
                break;
        }
    }

    /// Keys for the whole pane, as Explorer has them.
    async void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var control = IsDown(VirtualKey.Control);
        var alt = IsDown(VirtualKey.Menu);
        var shift = IsDown(VirtualKey.Shift);
        switch (e.Key)
        {
            case VirtualKey.Left when alt:
                e.Handled = true;
                await Model.GoBackAsync();
                break;
            case VirtualKey.Right when alt:
                e.Handled = true;
                await Model.GoForwardAsync();
                break;
            case VirtualKey.Up when alt:
                e.Handled = true;
                await Model.GoUpAsync();
                break;
            case VirtualKey.F5:
                e.Handled = true;
                await Model.RefreshAsync();
                break;
            case VirtualKey.F when control && Model.IsReady:
                e.Handled = true;
                ShowFilterBox(true);
                break;
            case VirtualKey.N when control && shift && Model.IsReady:
                e.Handled = true;
                await NewFolder();
                break;
        }
    }

    // Menus

    void OnSourceMenuOpening(object sender, object e) =>
        PaneMenus.FillSourceMenu(SourceMenu, Tab, Model.Source, source => _ = Tab.ShowAsync(source, Side));

    PaneSide Side => Tab.Panes.SideOf(Model) ?? PaneSide.Left;
    FilePaneModel? Other => Tab.Panes.Across(Model);

    void OnActionsMenuOpening(object sender, object e)
    {
        var menu = ActionsMenu.Items;
        menu.Clear();
        var ready = Model.IsReady;
        menu.Add(PaneMenus.Item("Refresh", "\uE72C", () => _ = Model.RefreshAsync(), ready, "actionRefresh"));
        menu.Add(PaneMenus.Item("New Folder…", "\uE8F4", () => _ = NewFolder(), ready, "actionNewFolder"));
        var hidden = new ToggleMenuFlyoutItem { Text = "Show Hidden Files", IsChecked = Model.ShowsHidden, IsEnabled = ready };
        AutomationProperties.SetAutomationId(hidden, "actionShowHidden");
        hidden.Click += (_, _) => Model.ShowsHidden = hidden.IsChecked;
        menu.Add(hidden);
        menu.Add(new MenuFlyoutSeparator());
        if (!Model.IsLocal) menu.Add(PaneMenus.Item("Upload…", "\uE898", () => _ = PickUpload(), ready, "actionUpload"));
        if (!Model.IsLocal) menu.Add(PaneMenus.Item("Upload Folder…", "\uE8B7", () => _ = PickUploadFolder(), ready, "actionUploadFolder"));
        if (Other is { IsReady: true } other)
        {
            menu.Add(PaneMenus.Item(Tab.SendTitle(Model), Model.IsLocal ? "\uE72A" : "\uE72B",
                () => _ = Send(Selected, other), ready && Selected.Count > 0, "actionSend"));
        }
        if (!Model.IsLocal) menu.Add(PaneMenus.Item("Download…", "\uE896", () => _ = PickDownload(Selected), ready && Selected.Count > 0, "actionDownload"));
        if (Model.IsLocal) menu.Add(PaneMenus.Item("Show in Explorer", "\uEC50", () => ShowInExplorer(Selected), true, "actionShowInExplorer"));
        if (!Model.IsLocal)
        {
            menu.Add(new MenuFlyoutSeparator());
            menu.Add(PaneMenus.Item("Close and Pick Another Host", "\uE711", () => _ = Tab.ShowAsync(null, Side), true, "actionClosePane"));
        }
    }

    void OnRowMenuOpening(object sender, object e)
    {
        var menu = RowMenu.Items;
        menu.Clear();
        if (!Model.IsReady)
        {
            menu.Add(PaneMenus.Item("Refresh", "\uE72C", () => _ = Model.RefreshAsync(), false));
            return;
        }
        var entries = Selected;
        if (entries.Count == 1)
        {
            var entry = entries[0];
            menu.Add(PaneMenus.Item("Open", "\uE8E5", () => _ = Open(entry), true, "rowOpen"));
            menu.Add(new MenuFlyoutSeparator());
        }
        if (entries.Count > 0)
        {
            if (Other is { IsReady: true } other)
                menu.Add(PaneMenus.Item(Tab.SendTitle(Model), Model.IsLocal ? "\uE72A" : "\uE72B", () => _ = Send(entries, other), true, "rowSend"));
            if (!Model.IsLocal) menu.Add(PaneMenus.Item("Download…", "\uE896", () => _ = PickDownload(entries), true, "rowDownload"));
        }
        if (entries.Count == 1 && entries[0].Kind != FileEntryKind.Drive)
        {
            var entry = entries[0];
            menu.Add(PaneMenus.Item("Rename…", "\uE8AC", () => _ = Rename(entry), true, "rowRename"));
            if (Model.SupportsPermissions)
                menu.Add(PaneMenus.Item("Permissions…", "\uE72E", () => _ = Permissions(entry), true, "rowPermissions"));
        }
        if (entries.Count > 0 && Model.IsLocal)
            menu.Add(PaneMenus.Item("Show in Explorer", "\uEC50", () => ShowInExplorer(entries), true, "rowShowInExplorer"));
        if (entries.Count > 0 && entries.All(entry => entry.Kind != FileEntryKind.Drive))
        {
            menu.Add(new MenuFlyoutSeparator());
            var delete = PaneMenus.Item(Model.IsLocal && OperatingSystem.IsWindows() ? "Move to Recycle Bin" : "Delete…", "\uE74D",
                () => _ = Delete(entries), true, "rowDelete");
            delete.Foreground = (Microsoft.UI.Xaml.Media.Brush)Res("NkAccentDangerBrush");
            menu.Add(delete);
        }
        if (entries.Count > 0) menu.Add(new MenuFlyoutSeparator());
        menu.Add(PaneMenus.Item("New Folder…", "\uE8F4", () => _ = NewFolder(), !FilePaths.IsTop(Model.Path, Model.Style), "rowNewFolder"));
        menu.Add(PaneMenus.Item("Refresh", "\uE72C", () => _ = Model.RefreshAsync(), true, "rowRefresh"));
    }

    // Actions

    async Task NewFolder()
    {
        if (XamlRoot is not { } root || FilePaths.IsTop(Model.Path, Model.Style)) return;
        if (await SftpDialogs.AskName(root, "New Folder", "Create", "", Model.NameProblem) is { } name)
            await Model.CreateFolderAsync(name);
    }

    async Task Rename(FileEntry entry)
    {
        if (XamlRoot is not { } root || entry.UnsafeName || entry.Kind == FileEntryKind.Drive) return;
        if (await SftpDialogs.AskName(root, "Rename", "Rename", entry.Name, Model.NameProblem, entry.DisplayName) is { } name)
            await Model.RenameAsync(entry, name);
    }

    async Task Delete(IReadOnlyList<FileEntry> entries)
    {
        if (XamlRoot is not { } root || entries.Count == 0) return;
        var recycle = Model.IsLocal && OperatingSystem.IsWindows();
        if (await SftpDialogs.Confirm(root, Model.DeleteQuestion(entries), Model.DeleteDetail, recycle ? "Move to Recycle Bin" : "Delete", destructive: !recycle))
            await Model.DeleteAsync(entries);
    }

    async Task Permissions(FileEntry entry)
    {
        if (XamlRoot is not { } root) return;
        if (await SftpDialogs.AskPermissions(root, entry) is { } mode) await Model.SetPermissionsAsync(entry, mode);
    }

    static void ShowInExplorer(IReadOnlyList<FileEntry> entries)
    {
        try
        {
            var first = entries.FirstOrDefault(entry => entry.Path.Length > 0);
            if (first is null) Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
            else Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{first.Path}\"") { UseShellExecute = true });
        }
        catch (Exception) { }
    }

    /// Copies entries of another pane, or this one's selection to the other, asking first
    /// about names already taken there.
    async Task Send(IReadOnlyList<FileEntry> entries, FilePaneModel to) => await Receive(Model, entries, to);

    async Task Receive(FilePaneModel from, IReadOnlyList<FileEntry> entries, FilePaneModel to)
    {
        var wanted = entries.Where(entry => !entry.UnsafeName && !entry.IsParent && entry.Kind != FileEntryKind.Drive).ToList();
        if (wanted.Count == 0 || XamlRoot is not { } root) return;
        var choice = ConflictChoice.Replace;
        var collisions = await Tab.CollisionsAsync(to, wanted.Select(entry => entry.Name));
        if (collisions.Count > 0)
        {
            if (await SftpDialogs.AskConflict(root, collisions) is not { } picked) return;
            choice = picked;
        }
        await Tab.SendAsync(from, wanted, to, choice);
    }

    async Task ReceivePaths(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || XamlRoot is not { } root || !Model.IsReady || FilePaths.IsTop(Model.Path, Model.Style)) return;
        var choice = ConflictChoice.Replace;
        var collisions = await Tab.CollisionsAsync(Model, paths.Select(SftpTabModel.LocalName));
        if (collisions.Count > 0)
        {
            if (await SftpDialogs.AskConflict(root, collisions, "Replace existing files?") is not { } picked) return;
            choice = picked;
        }
        await Tab.ImportAsync(paths, Model, choice);
    }

    Microsoft.UI.WindowId WindowId => XamlRoot.ContentIslandEnvironment.AppWindowId;

    async Task PickUpload()
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(WindowId);
        picker.FileTypeFilter.Add("*");
        var picked = await picker.PickMultipleFilesAsync();
        if (picked is { Count: > 0 }) await ReceivePaths(picked.Select(file => file.Path).ToList());
    }

    async Task PickUploadFolder()
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(WindowId);
        var picked = await picker.PickSingleFolderAsync();
        if (picked is not null) await ReceivePaths([picked.Path]);
    }

    async Task PickDownload(IReadOnlyList<FileEntry> entries)
    {
        if (entries.Count == 0 || XamlRoot is not { } root) return;
        var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(WindowId);
        var picked = await picker.PickSingleFolderAsync();
        if (picked is null) return;
        var choice = ConflictChoice.Replace;
        var collisions = await Tab.CollisionsInLocalFolderAsync(picked.Path, entries.Select(entry => entry.Name));
        if (collisions.Count > 0)
        {
            if (await SftpDialogs.AskConflict(root, collisions, "Replace files on this PC?") is not { } chosen) return;
            choice = chosen;
        }
        await Tab.DownloadAsync(Model, entries, picked.Path, choice);
    }

    // Retry and close

    void OnCancelConnecting(object sender, RoutedEventArgs e) => Model.CancelConnecting();
    void OnRetry(object sender, RoutedEventArgs e) => _ = Model.StartAsync();
    void OnClosePane(object sender, RoutedEventArgs e) => _ = Tab.ShowAsync(null, Side);

    // Drag and drop

    void OnDragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        var rows = e.Items.OfType<FileEntry>()
            .Where(entry => !entry.IsParent && !entry.UnsafeName && entry.Kind != FileEntryKind.Drive)
            .ToList();
        if (rows.Count == 0 || !Model.IsReady)
        {
            e.Cancel = true;
            return;
        }
        draggingFrom = Model.Id;
        // For a drop on the other pane: which pane, which rows. Only this app reads it.
        e.Data.SetData(SftpDragPayload.Format, new SftpDragPayload(Model.Id, rows.Select(row => row.RowId).ToList()).Encode());
        e.Data.RequestedOperation = DataPackageOperation.Copy;
        // For a drop on Explorer: the files themselves. A host's files are downloaded to a
        // private temporary folder when Explorer asks for them.
        var files = rows.Where(row => Model.IsLocal || row.Kind == FileEntryKind.File).ToList();
        if (files.Count > 0) e.Data.SetDataProvider(StandardDataFormats.StorageItems, request => ProvideFiles(request, files));
    }

    void OnDragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args) => draggingFrom = null;

    async void ProvideFiles(DataProviderRequest request, IReadOnlyList<FileEntry> rows)
    {
        var deferral = request.GetDeferral();
        try
        {
            var paths = new List<string>();
            if (Model.IsLocal)
            {
                paths.AddRange(rows.Select(row => row.Path));
            }
            else
            {
                var folder = Path.Combine(Path.GetTempPath(), "netkitty-drag-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                var result = await Tab.DownloadAsync(Model, rows, folder);
                paths.AddRange(Directory.EnumerateFiles(folder));
            }
            var items = new List<IStorageItem>();
            foreach (var path in paths)
            {
                if (Directory.Exists(path)) items.Add(await StorageFolder.GetFolderFromPathAsync(path));
                else if (File.Exists(path)) items.Add(await StorageFile.GetFileFromPathAsync(path));
            }
            request.SetData(items);
        }
        catch (Exception)
        {
            // Explorer gets nothing; the pane has said what failed, if anything did.
        }
        finally
        {
            deferral.Complete();
        }
    }

    void OnDragOver(object sender, DragEventArgs e)
    {
        var fromApp = e.DataView.Contains(SftpDragPayload.Format);
        var canDrop = Model.IsReady && !FilePaths.IsTop(Model.Path, Model.Style)
            && (fromApp ? draggingFrom != Model.Id : e.DataView.Contains(StandardDataFormats.StorageItems));
        e.AcceptedOperation = canDrop ? DataPackageOperation.Copy : DataPackageOperation.None;
        if (canDrop)
        {
            e.DragUIOverride.Caption = Model.IsLocal ? "Copy here" : "Upload to " + Model.Title;
            e.DragUIOverride.IsGlyphVisible = true;
        }
        DropHighlight.Visibility = canDrop ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnDragLeave(object sender, DragEventArgs e) => DropHighlight.Visibility = Visibility.Collapsed;

    async void OnDrop(object sender, DragEventArgs e)
    {
        DropHighlight.Visibility = Visibility.Collapsed;
        if (!Model.IsReady) return;
        var deferral = e.GetDeferral();
        try
        {
            if (e.DataView.Contains(SftpDragPayload.Format))
            {
                // Rows from a pane: only the pane id and the rows travel, so the entries come
                // from that pane's own listing.
                var text = await e.DataView.GetDataAsync(SftpDragPayload.Format) as string;
                deferral.Complete();
                deferral = null;
                if (SftpDragPayload.Decode(text) is { } payload && Tab.ResolveDrag(payload) is { } found && found.Pane != Model)
                    await Receive(found.Pane, found.Entries, Model);
                return;
            }
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                var items = await e.DataView.GetStorageItemsAsync();
                deferral.Complete();
                deferral = null;
                // Only real files and folders: a virtual item (a phone, a zip's inside) has no path.
                await ReceivePaths(items.Select(item => item.Path).Where(path => !string.IsNullOrEmpty(path)).ToList());
            }
        }
        catch (Exception error)
        {
            Model.ErrorMessage = error.Message;
        }
        finally
        {
            deferral?.Complete();
        }
    }
}
