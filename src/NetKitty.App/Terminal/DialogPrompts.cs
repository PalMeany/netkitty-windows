using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NetKitty.Core.Ffi;
using Screen = NetKitty.Logic.Terminal.ConnectionScreen;

namespace NetKitty.App.Terminal;

/// Host key and sign-in questions as dialogs over the main window, for connections that have
/// no pane to ask in: port forwards. Called on core threads; each question waits for the UI.
sealed class DialogPrompts : HostKeyVerifier, AuthPrompter
{
    static Task<T> OnUi<T>(Func<XamlRoot, Task<T>> ask, T fallback)
    {
        var reply = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = App.MainWindow;
        if (window is null || !window.DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    var root = window.Content?.XamlRoot;
                    reply.TrySetResult(root is null ? fallback : await ask(root));
                }
                catch (Exception) { reply.TrySetResult(fallback); }
            }))
            reply.TrySetResult(fallback);
        return reply.Task;
    }

    public Task<bool> ConfirmNewHost(PresentedHostKey key) => OnUi(async root =>
    {
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(new TextBlock { Text = Screen.Place(key.Host, key.Port), TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = Screen.NewHostBody, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = $"{key.Algorithm}\n{key.FingerprintSha256}", IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap,
            FontFamily = (Microsoft.UI.Xaml.Media.FontFamily)Application.Current.Resources["NkFontMono"] });
        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = Screen.NewHostTitle, Content = body,
            PrimaryButtonText = "Trust and Connect", CloseButtonText = "Don’t Connect", DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }, false);

    public Task<AuthPromptResponse> Prompt(AuthPromptRequest request) => OnUi<AuthPromptResponse>(async root =>
    {
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(new TextBlock { Text = Screen.AuthTarget(request), TextWrapping = TextWrapping.Wrap });
        var (name, instructions) = Screen.ServerText(request);
        if (name is not null || instructions is not null)
        {
            body.Children.Add(new TextBlock { Text = Screen.ServerTextLabel, FontSize = 12 });
            body.Children.Add(new TextBlock { Text = string.Join("\n", new[] { name, instructions }.Where(t => t is not null)), TextWrapping = TextWrapping.Wrap });
        }
        var reads = new List<Func<string>>();
        foreach (var field in request.Fields)
        {
            if (field.Echo)
            {
                var box = new TextBox { Header = Screen.FieldLabel(request, field) };
                reads.Add(() => box.Text);
                body.Children.Add(box);
            }
            else
            {
                var box = new PasswordBox { Header = Screen.FieldLabel(request, field) };
                reads.Add(() => box.Password);
                body.Children.Add(box);
            }
        }
        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = "Sign in", Content = body,
            PrimaryButtonText = "Continue", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary
            ? new AuthPromptResponse.Answers(reads.Select(read => read()).ToArray())
            : new AuthPromptResponse.Cancelled();
    }, new AuthPromptResponse.Cancelled());
}
