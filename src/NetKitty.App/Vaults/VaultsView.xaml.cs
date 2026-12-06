using Microsoft.UI.Xaml.Controls;
using NetKitty.Logic.App;

namespace NetKitty.App.Vaults;

public sealed partial class VaultsView : UserControl
{
    public VaultsView(AppModel model)
    {
        InitializeComponent();
        HostsList.ItemsSource = model.Vault.Hosts;
    }
}
