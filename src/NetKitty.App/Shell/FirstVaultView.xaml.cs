using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NetKitty.Logic.App;

namespace NetKitty.App.Shell;

public sealed partial class FirstVaultView : UserControl
{
    readonly AppModel model;

    public FirstVaultView(AppModel model)
    {
        this.model = model;
        InitializeComponent();
        model.Sync.PropertyChanged += OnChanged;
        model.PropertyChanged += OnChanged;
        Unloaded += (_, _) =>
        {
            model.Sync.PropertyChanged -= OnChanged;
            model.PropertyChanged -= OnChanged;
        };
        Update();
    }

    bool NeedsSignIn => model.Sync.SessionEnded || model.Status?.SignedIn == false;

    void OnChanged(object? sender, PropertyChangedEventArgs e) => DispatcherQueue.TryEnqueue(Update);

    void Update()
    {
        Message.Text = model.Sync.LastError
            ?? (NeedsSignIn ? "Sign in to bring your vault to this PC."
                : model.Sync.IsPostponed ? "The server is busy. NetKitty will try again shortly."
                : "Your vault arrives with the first sync.");
        Syncing.IsActive = model.Sync.IsSyncing;
        Syncing.Visibility = model.Sync.IsSyncing ? Visibility.Visible : Visibility.Collapsed;
        ActionButton.Visibility = model.Sync.IsSyncing ? Visibility.Collapsed : Visibility.Visible;
        ActionButton.Content = NeedsSignIn ? "Sign In…" : "Try Again";
    }

    async void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (NeedsSignIn) model.Present(new SignInFlow(model));
        else await model.SyncNow();
    }
}
