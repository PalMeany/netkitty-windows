using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NetKitty.Logic.App;
using NetKitty.Logic.Vault;

namespace NetKitty.App.Vaults;

/// Shows the FIDO2 prompts: "Touch your security key" while the core waits for a touch, and the
/// PIN field when the key asks for it. Shown over the main window, whatever tab is in front.
/// The PIN goes straight back to the core and is never kept.
static class SecurityKeyPromptPresenter
{
    static bool attached;
    static ContentDialog? open;

    public static void Attach(AppModel app, Func<XamlRoot?> fallbackRoot)
    {
        if (attached) return;
        attached = true;
        var prompts = app.SecurityKeys;
        prompts.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(SecurityKeyPrompts.Current)) return;
            Show(prompts, NetKitty.App.App.MainWindow?.Content?.XamlRoot ?? fallbackRoot());
        };
    }

    static async void Show(SecurityKeyPrompts prompts, XamlRoot? root)
    {
        open?.Hide();
        open = null;
        if (prompts.Current is not { } prompt || root is null) return;
        PasswordBox? pin = null;
        var lines = Nk.Column(Nk.SpaceSm, Nk.Text(prompt.PurposeText, wrap: true));
        if (prompt is SecurityKeyPrompt.Pin asking)
        {
            if (asking.Retry) lines.Children.Add(Nk.Notice("That PIN was wrong. Try again.", "NkAccentDangerBrush"));
            pin = new PasswordBox { PlaceholderText = "PIN" }.Id("securityKeyPin");
            lines.Children.Add(pin);
        }
        else
        {
            lines.Children.Add(Nk.Row(Nk.SpaceSm, new ProgressRing { IsActive = true, Width = 18, Height = 18 },
                Nk.Text("Touch your security key now.")));
        }
        var dialog = Dialogs.Make(root, prompt is SecurityKeyPrompt.Pin ? "Security key PIN" : "Touch your security key", lines,
            prompt is SecurityKeyPrompt.Pin ? "Continue" : null, "Cancel");
        open = dialog;
        var result = await dialog.ShowAsync();
        if (!ReferenceEquals(open, dialog)) return; // replaced by the next prompt
        open = null;
        if (prompt is SecurityKeyPrompt.Pin)
        {
            var value = result == ContentDialogResult.Primary ? pin?.Password : null;
            if (pin is not null) pin.Password = "";
            prompts.AnswerPin(value);
        }
        else if (result != ContentDialogResult.None || prompts.Current is SecurityKeyPrompt.Touch)
        {
            prompts.Cancel();
        }
    }
}
