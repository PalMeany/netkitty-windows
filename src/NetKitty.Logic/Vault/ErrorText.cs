using NetKitty.Core.Ffi;
using NetKitty.Logic.App;

namespace NetKitty.Logic.Vault;

/// Text for the UI from an error. Core errors never carry a secret, so nothing secret can reach this.
public static class ErrorText
{
    /// True for what the user chose to do, which must not be shown as a failure.
    public static bool IsUserChoice(Exception error) =>
        error is CoreException.AuthCancelled or CoreException.Cancelled or OperationCanceledException;

    /// The app's wording (`DisplayMessage`, from the shell), so every area says it the same way.
    public static string Display(Exception error) => error.DisplayMessage();
}
