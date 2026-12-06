using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NetKitty.Logic.Sftp;

namespace NetKitty.App.Sftp;

public sealed partial class TransfersPanel : UserControl
{
    /// Set once, before the panel is shown: XAML makes the panel, the tab gives it its queue.
    public TransferQueue Queue
    {
        get => queue;
        set
        {
            queue = value;
            Bindings?.Update();
        }
    }
    TransferQueue queue = new();

    public TransfersPanel()
    {
        InitializeComponent();
        SftpUi.NameRows<TransferItem>(TransferList, item => item.DisplayName);
    }

    public static Visibility AnyActive(int count) => count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public static Brush StatusBrush(TransferState state) => global::NetKitty.App.Shell.ThemeBrushes.Get(state switch
    {
        TransferState.Finished => "NkAccentSuccessBrush",
        TransferState.Failed => "NkAccentDangerBrush",
        _ => "NkTextSecondaryBrush",
    });

    void OnCancelItem(object sender, RoutedEventArgs e) => ((sender as FrameworkElement)?.Tag as TransferItem)?.Cancel();
    void OnCancelAll(object sender, RoutedEventArgs e) => Queue.CancelAll();
    void OnClear(object sender, RoutedEventArgs e) => Queue.ClearFinished();
}
