using Microsoft.UI.Xaml.Controls;
using NetKitty.Logic.Sftp;

namespace NetKitty.App.Sftp;

public sealed partial class SftpView : UserControl
{
    public SftpTabModel Model { get; }

    public SftpView(SftpTabModel model)
    {
        Model = model;
        InitializeComponent();
    }
}
