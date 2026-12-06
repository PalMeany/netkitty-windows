using Microsoft.UI.Xaml;
using NetKitty.Logic.App;

namespace NetKitty.App.Shell;

public sealed partial class MainWindow : Window
{
    public AppModel Model { get; }

    public MainWindow(AppModel model)
    {
        Model = model;
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarArea);
        Body.Content = new NetKitty.App.Vaults.VaultsView(model);
    }
}
