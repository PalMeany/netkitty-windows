using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Sftp;
using Windows.System;

namespace NetKitty.App.Sftp;

/// A pane with nothing in it yet: pick a host, or this PC.
public sealed partial class SftpPickerView : UserControl
{
    public SftpTabModel Tab { get; }
    public PaneSide Side { get; }

    public SftpPickerView(SftpTabModel tab, PaneSide side)
    {
        Tab = tab;
        Side = side;
        InitializeComponent();
        SftpUi.NameRows<NetKitty.Core.Ffi.HostRecord>(HostList, host => host.Label);
        Loaded += (_, _) =>
        {
            Refresh();
            if (Tab.Hosts is System.Collections.Specialized.INotifyCollectionChanged live)
                live.CollectionChanged += OnHostsChanged;
        };
        Unloaded += (_, _) =>
        {
            if (Tab.Hosts is System.Collections.Specialized.INotifyCollectionChanged live)
                live.CollectionChanged -= OnHostsChanged;
        };
    }

    void OnHostsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => Refresh();

    void Refresh()
    {
        var hosts = Tab.HostsMatching(Search.Text);
        HostList.ItemsSource = hosts;
        EmptyText.Text = Search.Text.Trim().Length == 0 ? "No hosts yet." : "No hosts match.";
        EmptyText.Visibility = hosts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnSearchChanged(object sender, TextChangedEventArgs e) => Refresh();

    void OnSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Enter opens the first match, as the Mac's picker does.
        if (e.Key == VirtualKey.Enter && HostList.Items.FirstOrDefault() is HostRecord { Id: { } id })
        {
            e.Handled = true;
            _ = Tab.ShowAsync(PaneSource.Host(id), Side);
        }
    }

    void OnHostClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is HostRecord { Id: { } id }) _ = Tab.ShowAsync(PaneSource.Host(id), Side);
    }

    void OnShowLocal(object sender, RoutedEventArgs e) => _ = Tab.ShowAsync(PaneSource.Local, Side);

    void OnSourceMenuOpening(object sender, object e) =>
        PaneMenus.FillSourceMenu(SourceMenu, Tab, null, source => _ = Tab.ShowAsync(source, Side));
}
