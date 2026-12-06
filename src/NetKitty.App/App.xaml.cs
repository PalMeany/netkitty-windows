using Microsoft.UI.Xaml;
using NetKitty.Core.Platform;
using NetKitty.Logic.App;
using NetKitty.App.Shell;

namespace NetKitty.App;

public partial class App : Application
{
    public static AppModel Model { get; private set; } = null!;
    public static MainWindow? MainWindow { get; private set; }

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var environment = new AppEnvironment
        {
            DataDirectory = AppEnvironment.DefaultDataDirectory(),
            SecretStore = WindowsSecretStores.ForThisUser(),
        };
        Model = new AppModel(environment);
        Model.Start();
        MainWindow = new MainWindow(Model);
        MainWindow.Activate();
    }
}
