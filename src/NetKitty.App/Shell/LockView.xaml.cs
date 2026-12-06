using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using NetKitty.Logic.App;

namespace NetKitty.App.Shell;

public sealed partial class LockView : UserControl
{
    readonly AppModel model;
    string? ownError;

    public LockView(AppModel model)
    {
        this.model = model;
        InitializeComponent();
        model.PropertyChanged += OnModelChanged;
        Unloaded += (_, _) => model.PropertyChanged -= OnModelChanged;
        Loaded += (_, _) =>
        {
            model.PropertyChanged -= OnModelChanged;
            model.PropertyChanged += OnModelChanged;
            Update();
            UnlockButton.Focus(FocusState.Programmatic);
        };
        // Enter unlocks, as the default button does on the Mac.
        KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter && !model.KeyIsMissing) OnUnlockClick(this, new RoutedEventArgs());
        };
        Update();
    }

    void OnModelChanged(object? sender, PropertyChangedEventArgs e) => Update();

    void Update()
    {
        var missing = model.KeyIsMissing;
        UnlockPanel.Visibility = missing ? Visibility.Collapsed : Visibility.Visible;
        MissingKeyPanel.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
        MissingKeyText.Text = model.UnlockError ?? "";
        UnlockButton.IsEnabled = !model.UnlockInProgress;
        Working.IsActive = model.UnlockInProgress;
        Working.Visibility = model.UnlockInProgress ? Visibility.Visible : Visibility.Collapsed;
        var error = ownError ?? (missing ? null : model.UnlockError);
        ErrorText.Text = error ?? "";
        ErrorText.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
    }

    async void OnUnlockClick(object sender, RoutedEventArgs e)
    {
        ownError = null;
        await model.Unlock();
    }

    void OnSignInClick(object sender, RoutedEventArgs e) => model.Present(new SignInFlow(model));

    async void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        if (!await Dialogs.Confirm(XamlRoot, "Remove the vault from this PC?",
                "Anything that was not synced is lost for good.", "Remove Vault")) return;
        try
        {
            await model.RemoveVaultFromDevice();
        }
        catch (Exception error)
        {
            ownError = error.DisplayMessage();
            Update();
        }
    }
}
