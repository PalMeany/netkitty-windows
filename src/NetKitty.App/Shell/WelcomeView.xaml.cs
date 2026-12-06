using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NetKitty.App.Settings;
using NetKitty.Logic.App;

namespace NetKitty.App.Shell;

public sealed partial class WelcomeView : UserControl
{
    readonly AppModel model;

    public WelcomeView(AppModel model)
    {
        this.model = model;
        InitializeComponent();
        ServerText.Text = model.ServerUrl;
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppModel.Status)) ServerText.Text = model.ServerUrl;
        };
        Loaded += (_, _) => CreateButton.Focus(FocusState.Programmatic);
    }

    async void OnCreateClick(object sender, RoutedEventArgs e)
    {
        CreateButton.IsEnabled = false;
        ErrorText.Visibility = Visibility.Collapsed;
        try
        {
            await model.CreateLocalVault();
        }
        catch (Exception error)
        {
            ErrorText.Text = error.DisplayMessage();
            ErrorText.Visibility = Visibility.Visible;
        }
        finally
        {
            CreateButton.IsEnabled = true;
        }
    }

    void OnSignInClick(object sender, RoutedEventArgs e) => model.Present(new SignInFlow(model));
    void OnCreateAccountClick(object sender, RoutedEventArgs e) => model.Present(new RegisterFlow(model));
    void OnRecoverClick(object sender, RoutedEventArgs e) => model.Present(new RecoveryFlow(model));
    void OnChangeServerClick(object sender, RoutedEventArgs e) => Sheets.For(this)?.Show(new ServerSheet(model), 480);
}
