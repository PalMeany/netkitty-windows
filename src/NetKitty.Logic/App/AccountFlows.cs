using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.App;

/// The recovery code and optional secret key, shown once.
public sealed record IssuedSecrets(string? RecoveryCode, string? SecretKey);

/// The account address. The server takes only a plain `local@domain`, and refusing anything
/// else here saves a round trip and says why. It trims, as the server does.
public static class AccountEmail
{
    const string Refused = "<>\"()[],;:\\";

    public static string Cleaned(string text) => text.Trim();

    public static bool IsPlain(string text)
    {
        var email = Cleaned(text);
        if (System.Text.Encoding.UTF8.GetByteCount(email) > 254) return false;
        if (email.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || Refused.Contains(c))) return false;
        var parts = email.Split('@');
        return parts.Length == 2 && parts[0].Length > 0 && parts[1].Length > 0;
    }

    /// Why a typed address won't do, or null when it will or nothing has been typed yet.
    public static string? Problem(string text) =>
        Cleaned(text).Length == 0 || IsPlain(text) ? null : "Enter a plain address, like name@example.com.";
}

/// What to say after `DetachFromServer`, when what the user wanted was to sign in or recover.
public static class VaultDetached
{
    public const string Message =
        "The vault stays on this PC, and it no longer belongs to the old account. Signing in to "
        + "an existing account or recovering one is still refused while it’s here, because vaults "
        + "can’t merge. You can create a new account with it.";
}

public static class PasswordRules
{
    /// Why a new password is refused, or null when it is fine.
    public static string? Problem(string password)
    {
        if (password.Length == 0) return null;
        try
        {
            NetkittyFfiMethods.CheckNewPassword(password);
            return null;
        }
        catch (CoreException.WeakPassword weak)
        {
            return weak.reason;
        }
        catch (Exception error)
        {
            return error.DisplayMessage();
        }
    }
}

/// The server URL field, used by first run and by Settings.
public sealed partial class ServerForm(AppModel app) : ObservableObject
{
    [ObservableProperty] private string url = app.ServerUrl;
    [ObservableProperty] private bool allowInsecure = app.AllowInsecureServer;
    [ObservableProperty] private ServerInfo? info;
    [ObservableProperty] private string? error;
    [ObservableProperty] private bool isChecking;

    public string TrimmedUrl => Url.Trim();
    public string DefaultUrl => NetkittyFfiMethods.DefaultServerUrl();

    /// Confirms the URL is a compatible server, and makes it the one the core uses.
    public async Task<bool> Apply()
    {
        IsChecking = true;
        Error = null;
        Info = null;
        try
        {
            Info = await app.SetServer(TrimmedUrl, AllowInsecure);
            return true;
        }
        catch (Exception e)
        {
            Error = e.DisplayMessage();
            return false;
        }
        finally
        {
            IsChecking = false;
        }
    }

    /// Reads the server's rules without changing anything.
    public async Task Check()
    {
        IsChecking = true;
        Error = null;
        try
        {
            Info = await NetkittyFfiMethods.ValidateServer(TrimmedUrl, AllowInsecure);
        }
        catch (Exception e)
        {
            Info = null;
            Error = e.DisplayMessage();
        }
        finally
        {
            IsChecking = false;
        }
    }
}

/// The steps each credential flow has after its details: show, confirm, commit, and what
/// happens if the commit can't be confirmed.
public abstract record CommitStep
{
    public sealed record SaveCredentials : CommitStep;
    /// The outcome is unknown, and the same object can be sent again.
    public sealed record RetryCommit : CommitStep;
    /// The server asked to wait. The same object goes again when the user is ready.
    public sealed record WaitAndRetry(ulong? RetryAfter) : CommitStep;
    /// The outcome is unknown, and only signing in can settle it.
    public sealed record CheckBySigningIn : CommitStep;
}

/// What to do after a `Complete…` call fails. Pending objects hold the exact bytes for the
/// server, so whether the same object may be sent again is the whole question.
public abstract record CommitFailure
{
    /// The outcome is unknown. Send the same object again, and never prepare a new one: that
    /// would throw away the credentials the user just saved.
    public sealed record Retry : CommitFailure;
    /// A rate limit. The same object goes again in a moment, and nothing went wrong.
    public sealed record Busy(ulong? RetryAfter) : CommitFailure;
    /// It may have landed, and sending it again can't tell. Only signing in can.
    public sealed record SignInToCheck : CommitFailure;
    /// Nothing changed, so what the user saved is no use.
    public sealed record StartOver(string Message) : CommitFailure;

    public static CommitFailure From(Exception error) => error switch
    {
        CoreException.CredentialChangeUnknown e => e.mayRetry ? new Retry() : new SignInToCheck(),
        _ when error.IsRateLimited() => new Busy(error.RetryAfterSeconds()),
        _ => new StartOver(error.DisplayMessage()),
    };

    /// The screen this leads to, or null when the flow starts over.
    public CommitStep? Step => this switch
    {
        Retry => new CommitStep.RetryCommit(),
        Busy b => new CommitStep.WaitAndRetry(b.RetryAfter),
        SignInToCheck => new CommitStep.CheckBySigningIn(),
        _ => null,
    };

    /// True while the same pending object can still be sent.
    public bool KeepsPending => this is Retry or Busy;
}

/// Sorts failures for one flow. It remembers what an earlier failure proved, so that a later
/// refusal can't be read as "nothing changed" when the change may have landed.
public sealed class CommitTracker
{
    bool mayHaveLanded;
    bool pendingWasEmptied;

    /// A lock empties the pending object, so nothing can be sent again after one.
    public void NoteLock() => pendingWasEmptied = true;

    public CommitFailure Judge(Exception error)
    {
        var failure = CommitFailure.From(error);
        if (failure is CommitFailure.Retry) mayHaveLanded = true;
        if (pendingWasEmptied && failure.KeepsPending) return new CommitFailure.SignInToCheck();
        if (mayHaveLanded && failure is CommitFailure.StartOver) return new CommitFailure.SignInToCheck();
        return failure;
    }
}

/// What a lock leaves of a flow. The core empties pending objects on lock, so a flow can't go
/// on from where it was, and it must not fail silently when the user comes back.
public enum LockOutcome { Untouched, StartOver, SignInToCheck }

public static class LockOutcomes
{
    public static LockOutcome For(CommitStep? step) => step switch
    {
        null or CommitStep.CheckBySigningIn => LockOutcome.Untouched,
        CommitStep.SaveCredentials => LockOutcome.StartOver,
        _ => LockOutcome.SignInToCheck,
    };

    public const string StartOverMessage =
        "NetKitty locked before this was sent, so nothing changed, and what you saved won’t work. Please start again.";
    public const string SignInMessage =
        "NetKitty locked before this could be confirmed, and it can’t send it again.";
}

public static class CredentialTexts
{
    /// Why the core refused to prepare over an earlier change of the same kind.
    public const string UndecidedChange =
        "An earlier change is still waiting for an answer from the server, and what you saved "
        + "for it may be in force. Go back to it and try again, or stop trying and sign in with "
        + "what you saved. Locking NetKitty also ends it.";

    /// The in-force notice for `CredentialsCommitted.SecretStoreFailure`.
    public static string? SecretStoreNotice(string? failure) => failure is null ? null
        : "Your change is in force, but this PC couldn’t store the secret key. The next time you "
          + "sign in here, NetKitty will ask for the key you saved.";

    public const string PasswordOnlyTitle = "Password only";
    public const string PasswordOnlyText =
        "Sign in anywhere with just your password. If the server’s data were ever stolen, your "
        + "password’s strength is all that protects the vault.";
    public const string SecretKeyTitle = "Password and secret key";
    public const string SecretKeyText =
        "A random key is added to your password, so stolen data can’t be guessed at. You have to "
        + "bring the key to every new device yourself.";
    public const string SecretsWarning =
        "NetKitty can’t show these again and can’t reset them. Your vault is end-to-end encrypted, "
        + "so without them a forgotten password means the vault is gone.";
    public const string RetryText =
        "The server may not have made the change yet. Trying again is safe, and it sends exactly "
        + "the same change. Keep what you saved.";
    public const string WaitText =
        "Nothing went wrong. Trying again sends exactly the same change, so keep what you saved.";
    public const string CheckText =
        "NetKitty couldn’t confirm whether the server made the change. Sign in with the new "
        + "credentials you saved. If that’s refused, nothing changed, and your old credentials still work.";
    public const string LocalVaultText =
        "It belongs to another account, or to no account, and vaults can’t be merged. Removing it "
        + "loses any changes that were not synced, for good. Anything already synced to its own "
        + "account stays there.";
    public const string KdfChangedText =
        "This is expected if you changed your password or recovered this account on another device. "
        + "If you didn’t, it’s suspicious: a server could do this to make your password easier to "
        + "guess, so don’t continue. Nothing has been sent yet.";
}

/// A flow in progress, as `CredentialFlow` on the Mac. The app shows the dialog for the one
/// in `AppModel.CredentialFlow`.
public abstract partial class CredentialFlow : ObservableObject
{
    protected readonly AppModel App;
    protected CredentialFlow(AppModel app) => App = app;

    [ObservableProperty] private bool isWorking;
    [ObservableProperty] private string? error;
    [ObservableProperty] private string? notice;

    /// True while closing would lose something that exists nowhere else.
    public virtual bool HoldsPendingChange => false;
    /// True while a lock would cost the user this flow's progress.
    public virtual bool WouldLoseWorkOnLock => HoldsPendingChange;
    public virtual void VaultLocked() { }

    protected async Task Working(Func<Task> work)
    {
        IsWorking = true;
        try { await work(); }
        finally { IsWorking = false; }
    }
}

/// The new password rules every credential flow shares.
public abstract partial class NewPasswordFlow(AppModel app) : CredentialFlow(app)
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PasswordProblem), nameof(CanSetPassword))]
    private string newPassword = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PasswordProblem), nameof(CanSetPassword))]
    private string confirmPassword = "";

    /// Null until the user picks: the two modes are a real trade-off, so neither is a default.
    [ObservableProperty] private AccountSecurity? security;
    [ObservableProperty] private bool savedConfirmed;
    [ObservableProperty] private IssuedSecrets? issued;
    /// Set while the flow is past its details, on the commit's steps.
    [ObservableProperty] private CommitStep? commitStep;
    /// The device's vault belongs to someone else, and the user has to decide about it.
    [ObservableProperty] private bool needsVaultRemoval;

    protected readonly CommitTracker Tracker = new();

    public string? PasswordProblem =>
        PasswordRules.Problem(NewPassword) is { } problem ? problem
        : ConfirmPassword.Length > 0 && ConfirmPassword != NewPassword ? "The passwords do not match."
        : null;

    public bool CanSetPassword => NewPassword.Length > 0 && NewPassword == ConfirmPassword && PasswordProblem is null;

    public override bool HoldsPendingChange => CommitStep is not null;

    protected void ClearPasswords()
    {
        NewPassword = "";
        ConfirmPassword = "";
    }

    /// Stops sending, when the user would rather find out by signing in later.
    public void StopTrying()
    {
        DropPending();
        CommitStep = new CommitStep.CheckBySigningIn();
    }

    partial void OnCommitStepChanged(CommitStep? value)
    {
        if (value is not null) EnterCommit();
        OnPropertyChanged(nameof(HoldsPendingChange));
    }

    /// The flow's own step for "on the commit's steps".
    protected abstract void EnterCommit();
    protected abstract void DropPending();
    /// Back to the first step, with what was saved thrown away.
    protected abstract void Restart();

    /// After a failed commit.
    protected void Handle(CommitFailure failure, string startOverSuffix)
    {
        if (!failure.KeepsPending) DropPending();
        if (failure.Step is { } next) CommitStep = next;
        else if (failure is CommitFailure.StartOver start)
        {
            Issued = null;
            SavedConfirmed = false;
            CommitStep = null;
            Restart();
            Error = start.Message + startOverSuffix;
        }
    }

    public override void VaultLocked()
    {
        Tracker.NoteLock();
        // A commit on its way sorts itself out when it returns.
        if (IsWorking) return;
        switch (LockOutcomes.For(CommitStep))
        {
            case LockOutcome.StartOver:
                DropPending();
                Issued = null;
                SavedConfirmed = false;
                CommitStep = null;
                Restart();
                Error = LockOutcomes.StartOverMessage;
                break;
            case LockOutcome.SignInToCheck:
                DropPending();
                CommitStep = new CommitStep.CheckBySigningIn();
                Error = LockOutcomes.SignInMessage;
                break;
        }
    }

    /// Check by signing in: the sign-in that tells whether the change landed.
    public SignInFlow CheckBySigningIn() => new(App)
    {
        ConfirmingChange = true,
        ShowSecretKey = Issued?.SecretKey is not null,
    };
}

/// Signing in, or signing in to find out whether a change landed (`ConfirmingChange`): then
/// a refusal means it did not.
public sealed partial class SignInFlow(AppModel app) : CredentialFlow(app)
{
    public bool ConfirmingChange { get; init; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanSubmit))] private string email = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanSubmit))] private string password = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanSubmit), nameof(SecretKeyProblem))] private string secretKey = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanSubmit), nameof(SecretKeyProblem))] private bool showSecretKey;
    /// The device has a vault of another account: the user has to decide about it.
    [ObservableProperty] private bool vaultExists;
    /// The account's key derivation changed: the user has to say whether they did that.
    [ObservableProperty] private bool kdfChanged;
    [ObservableProperty] private bool finished;

    public string Header => ConfirmingChange ? "Sign in with what you saved" : $"Sign in to {App.ServerUrl}";

    public bool SecretKeyProblem => ShowSecretKey && SecretKey.Length > 0 && !NetkittyFfiMethods.IsValidSecretKey(SecretKey);
    public bool CanSubmit => Email.Length > 0 && Password.Length > 0 && !SecretKeyProblem;

    public Task Submit() => Working(async () =>
    {
        Error = null;
        try
        {
            await App.SignIn(Email, Password, ShowSecretKey && SecretKey.Length > 0 ? SecretKey : null);
            Password = "";
            SecretKey = "";
            Finished = true;
            App.Dismiss(this);
        }
        catch (CoreException.SecretKeyRequired)
        {
            ShowSecretKey = true;
            Error = "This account uses a secret key. Enter the one you saved to continue.";
        }
        catch (CoreException.LocalVaultExists)
        {
            VaultExists = true;
        }
        catch (CoreException.KdfChanged)
        {
            KdfChanged = true;
        }
        catch (CoreException.WrongCredentials) when (ConfirmingChange)
        {
            Error = "That was refused, so nothing changed. Your old credentials still work, and you can start over with them.";
        }
        catch (Exception e)
        {
            Error = e.DisplayMessage();
        }
    });

    /// "I Changed It": the user's own answer, and only then.
    public async Task AcceptKdfChangeAndSignIn()
    {
        KdfChanged = false;
        try
        {
            App.AcceptKdfChange();
        }
        catch (Exception e)
        {
            Error = e.DisplayMessage();
            return;
        }
        await Submit();
    }

    public async Task RemoveVaultAndSignIn()
    {
        VaultExists = false;
        try
        {
            await App.RemoveVaultFromDevice();
        }
        catch (Exception e)
        {
            Error = e.DisplayMessage();
            return;
        }
        await Submit();
    }

    /// Keeping the items won't let the user sign in here, but it is the safe way out.
    public async Task Detach()
    {
        VaultExists = false;
        try
        {
            await App.DetachFromServer();
            Error = VaultDetached.Message;
        }
        catch (Exception e)
        {
            Error = e.DisplayMessage();
        }
    }
}

public enum RegisterStep { Details, Commit, VerifyEmail, EnterSecretKey, Finished }

/// Creating an account.
public sealed partial class RegisterFlow(AppModel app) : NewPasswordFlow(app)
{
    /// Before the user saves what was issued: the key comes back into it.
    public const string SecretKeyNote =
        "If this server asks you to confirm your email, you’ll type the secret key here right "
        + "after, so keep it at hand.";
    /// After the commit, while the address is waiting to be confirmed.
    public const string VerificationSecretKeyNote =
        "After this you’ll type the secret key you saved. NetKitty keeps nothing from a "
        + "registration until the address is confirmed, so this PC doesn’t have the key.";

    [ObservableProperty] private string email = "";
    [ObservableProperty] private string inviteCode = "";
    [ObservableProperty] private string verificationToken = "";
    [ObservableProperty] private string secretKey = "";
    [ObservableProperty] private RegisterStep step = RegisterStep.Details;
    /// The answer to Resend, which never says whether a mail went out.
    [ObservableProperty] private string? resendNotice;
    /// The server's rules, read when the flow opens: closed, or invite only.
    [ObservableProperty] private ServerInfo? server;

    PendingRegistration? pending;
    /// A token works once, so signing in again must not spend it again.
    bool addressConfirmed;

    public bool Closed => Server?.Registration == "closed";
    public bool NeedsInvite => Server?.Registration == "invite";
    public bool UsesSecretKey => Security == AccountSecurity.PasswordAndSecretKey;
    public bool CanSubmit => AccountEmail.IsPlain(Email) && Security is not null && CanSetPassword && !Closed;
    public bool CanFinishWithSecretKey => NetkittyFfiMethods.IsValidSecretKey(SecretKey);
    public string? DetailsProblem => AccountEmail.Problem(Email) ?? PasswordProblem;

    protected override void EnterCommit() => Step = RegisterStep.Commit;

    protected override void DropPending()
    {
        pending?.Dispose();
        pending = null;
    }

    protected override void Restart() => Step = RegisterStep.Details;

    public async Task LoadServer()
    {
        try { Server = await NetkittyFfiMethods.ValidateServer(App.ServerUrl, App.AllowInsecureServer); }
        catch { Server = null; }
        OnPropertyChanged(nameof(CanSubmit));
    }

    public Task Prepare() => Working(async () =>
    {
        if (App.Core is null || Security is not { } security) return;
        Error = null;
        try
        {
            var prepared = await App.Core.PrepareRegistration(AccountEmail.Cleaned(Email), NewPassword, security,
                InviteCode.Length == 0 ? null : InviteCode);
            pending = prepared;
            Issued = prepared.Credentials() is { } c ? new IssuedSecrets(c.RecoveryCode, c.SecretKey) : null;
            CommitStep = new CommitStep.SaveCredentials();
        }
        catch (CoreException.LocalVaultExists)
        {
            NeedsVaultRemoval = true;
        }
        catch (CoreException.CredentialChangeUnknown)
        {
            Error = CredentialTexts.UndecidedChange;
        }
        catch (Exception e)
        {
            Error = e.DisplayMessage();
        }
    });

    public async Task RemoveVaultAndPrepare()
    {
        NeedsVaultRemoval = false;
        try { await App.RemoveVaultFromDevice(); }
        catch (Exception e) { Error = e.DisplayMessage(); return; }
        await Prepare();
    }

    /// Keeps every item, and registers them under this address instead of the old account.
    public async Task DetachAndPrepare()
    {
        NeedsVaultRemoval = false;
        try { await App.DetachFromServer(); }
        catch (Exception e) { Error = e.DisplayMessage(); return; }
        await Prepare();
    }

    /// Commits, the first time and on every retry, with the same object.
    public Task Commit() => Working(async () =>
    {
        if (App.Core is null || pending is null || !SavedConfirmed) return;
        Error = null;
        try
        {
            var committed = await App.Core.CompleteRegistration(pending);
            DropPending();
            Issued = null;
            Notice = CredentialTexts.SecretStoreNotice(committed.SecretStoreFailure);
            CommitStep = null;
            if (committed.VerificationPending)
            {
                // An address someone else holds gets the same answer, so a fresh device stays
                // fresh, and the core stores nothing until the sign-in after verifying.
                App.Refresh();
                Step = RegisterStep.VerifyEmail;
            }
            else
            {
                ClearPasswords();
                Step = RegisterStep.Finished;
                await App.DidUnlock();
            }
        }
        catch (Exception e)
        {
            Handle(Tracker.Judge(e), " Nothing changed. Please start again.");
        }
    });

    /// Asks for the mail again. The server answers the same whatever it did, so that this
    /// can't be used to find out who has an account, and the words here can't claim more.
    public Task ResendVerification() => Working(async () =>
    {
        if (App.Core is null) return;
        Error = null;
        ResendNotice = null;
        try
        {
            await App.Core.ResendVerification(AccountEmail.Cleaned(Email));
            ResendNotice = "If this address is still waiting to be confirmed, a new email is on its way. It can take a minute.";
        }
        catch (Exception e)
        {
            Error = e.DisplayMessage();
        }
    });

    /// The address was wrong or the email never comes. The items stay on this PC, and the
    /// form comes back to register them under another address.
    public Task UseDifferentAddress() => Working(async () =>
    {
        Error = null;
        try
        {
            // Only a vault that was here already joined the account.
            if (App.Status?.SignedIn == true) await App.DetachFromServer();
            VerificationToken = "";
            ResendNotice = null;
            Issued = null;
            SavedConfirmed = false;
            Step = RegisterStep.Details;
        }
        catch (Exception e)
        {
            Error = e.DisplayMessage();
        }
    });

    /// The user left the email step, or the key step after it. Signing in finishes this later.
    public async Task LeaveVerification()
    {
        ClearPasswords();
        SecretKey = "";
        await App.DidUnlock();
    }

    /// Closing the dialog: dropping the flow drops its pending object, which undoes
    /// everything so far.
    public async Task Close()
    {
        var leaving = Step;
        DropPending();
        App.Dismiss(this);
        if (leaving is RegisterStep.VerifyEmail or RegisterStep.EnterSecretKey) await LeaveVerification();
    }

    public Task Verify() => Working(async () =>
    {
        if (App.Core is null) return;
        Error = null;
        if (!addressConfirmed)
        {
            try
            {
                await App.Core.VerifyEmail(VerificationToken.Trim());
                addressConfirmed = true;
            }
            catch (Exception e)
            {
                Error = e.DisplayMessage();
                return;
            }
        }
        if (UsesSecretKey) Step = RegisterStep.EnterSecretKey;
        else await FirstSignIn(null);
    });

    public Task FinishWithSecretKey() => Working(async () =>
    {
        Error = null;
        await FirstSignIn(SecretKey);
    });

    /// The first sign-in. This is what stores the account on this PC, and the first sync
    /// after it is what brings the vault to a fresh device.
    async Task FirstSignIn(string? key)
    {
        try
        {
            await App.SignIn(AccountEmail.Cleaned(Email), NewPassword, key);
            ClearPasswords();
            SecretKey = "";
            Step = RegisterStep.Finished;
        }
        catch (CoreException.SecretKeyRequired)
        {
            Step = RegisterStep.EnterSecretKey;
        }
        catch (Exception e)
        {
            Error = e.DisplayMessage();
        }
    }

    partial void OnEmailChanged(string value) => NotifyForm();
    partial void OnStepChanged(RegisterStep value) => OnPropertyChanged(nameof(HoldsPendingChange));
    void NotifyForm()
    {
        OnPropertyChanged(nameof(CanSubmit));
        OnPropertyChanged(nameof(DetailsProblem));
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(NewPassword) or nameof(ConfirmPassword) or nameof(Security) or nameof(Server))
        {
            NotifyForm();
            if (e.PropertyName is nameof(Server))
            {
                OnPropertyChanged(nameof(Closed));
                OnPropertyChanged(nameof(NeedsInvite));
            }
            if (e.PropertyName is nameof(Security)) OnPropertyChanged(nameof(UsesSecretKey));
        }
        if (e.PropertyName is nameof(SecretKey)) OnPropertyChanged(nameof(CanFinishWithSecretKey));
    }
}

public enum ChangePasswordStep { Details, Commit, Finished }

/// Changing the password. The saved-credentials step appears only if the change issued a
/// new secret key. Without one there is nothing to show, so it commits straight away.
public sealed partial class ChangePasswordFlow : NewPasswordFlow
{
    [ObservableProperty] private string currentPassword = "";
    [ObservableProperty] private ChangePasswordStep step = ChangePasswordStep.Details;

    PendingPasswordChange? pending;

    /// Starts on the account's own mode, so that nothing can quietly move a secret key
    /// account to password only. Null when the device doesn't know, and then the user picks.
    public ChangePasswordFlow(AppModel app) : base(app) => Security = app.Status?.Security;

    public bool CanSubmit => CurrentPassword.Length > 0 && Security is not null && CanSetPassword;

    protected override void EnterCommit() => Step = ChangePasswordStep.Commit;

    protected override void DropPending()
    {
        pending?.Dispose();
        pending = null;
    }

    protected override void Restart() => Step = ChangePasswordStep.Details;

    public async Task Prepare()
    {
        if (App.Core is null || Security is not { } security) return;
        IsWorking = true;
        Error = null;
        try
        {
            var prepared = await App.Core.PreparePasswordChange(CurrentPassword, NewPassword, security);
            pending = prepared;
            CurrentPassword = "";
            ClearPasswords();
            IsWorking = false;
            if (prepared.NewSecretKey() is { } key)
            {
                Issued = new IssuedSecrets(null, key);
                CommitStep = new CommitStep.SaveCredentials();
            }
            else
            {
                SavedConfirmed = true;
                await Commit();
            }
        }
        catch (CoreException.CredentialChangeUnknown)
        {
            Error = CredentialTexts.UndecidedChange;
        }
        catch (Exception e)
        {
            Error = e.DisplayMessage();
        }
        finally
        {
            IsWorking = false;
        }
    }

    public Task Commit() => Working(async () =>
    {
        if (App.Core is null || pending is null || !SavedConfirmed) return;
        Error = null;
        try
        {
            var committed = await App.Core.CompletePasswordChange(pending);
            DropPending();
            Issued = null;
            Notice = CredentialTexts.SecretStoreNotice(committed.SecretStoreFailure);
            CommitStep = null;
            Step = ChangePasswordStep.Finished;
        }
        catch (Exception e)
        {
            Handle(Tracker.Judge(e), " Your password has not changed.");
        }
    });

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(CurrentPassword) or nameof(NewPassword) or nameof(ConfirmPassword) or nameof(Security))
            OnPropertyChanged(nameof(CanSubmit));
    }
}

public enum RecoveryStep { Code, NewPassword, Commit, Finished }

/// Recovery: the code, the new password, the new credentials, and only then the commit.
public sealed partial class RecoveryFlow : NewPasswordFlow
{
    [ObservableProperty] private string email = "";
    [ObservableProperty] private string recoveryCode = "";
    [ObservableProperty] private RecoveryStep step = RecoveryStep.Code;

    PendingRecovery? recovery;

    /// Starts on what this device knows of the account. A device that has never signed in
    /// doesn't, so the user picks.
    public RecoveryFlow(AppModel app) : base(app) => Security = app.Status?.Security;

    public bool CodeIsValid => NetkittyFfiMethods.IsValidRecoveryCode(RecoveryCode);
    public bool CanBegin => Email.Trim().Length > 0 && CodeIsValid;
    public bool CanChoosePassword => Security is not null && CanSetPassword;

    public override bool WouldLoseWorkOnLock => Step == RecoveryStep.NewPassword || HoldsPendingChange;

    protected override void EnterCommit() => Step = RecoveryStep.Commit;

    protected override void DropPending()
    {
        recovery?.Dispose();
        recovery = null;
    }

    protected override void Restart() => Step = RecoveryStep.Code;

    public Task Begin() => Working(async () =>
    {
        if (App.Core is null) return;
        Error = null;
        try
        {
            recovery = await App.Core.BeginRecovery(AccountEmail.Cleaned(Email), RecoveryCode);
            RecoveryCode = "";
            Step = RecoveryStep.NewPassword;
        }
        catch (CoreException.LocalVaultExists)
        {
            NeedsVaultRemoval = true;
        }
        catch (CoreException.CredentialChangeUnknown)
        {
            Error = CredentialTexts.UndecidedChange;
        }
        catch (Exception e)
        {
            Error = e.DisplayMessage();
        }
    });

    public async Task RemoveVaultAndBegin()
    {
        NeedsVaultRemoval = false;
        try { await App.RemoveVaultFromDevice(); }
        catch (Exception e) { Error = e.DisplayMessage(); return; }
        await Begin();
    }

    /// Keeps the vault's items on this PC, out of the old account. Recovering is still
    /// refused while a vault is here, so this ends the flow rather than continuing it.
    public async Task Detach()
    {
        NeedsVaultRemoval = false;
        try
        {
            await App.DetachFromServer();
            Error = VaultDetached.Message;
        }
        catch (Exception e)
        {
            Error = e.DisplayMessage();
        }
    }

    public Task Prepare() => Working(async () =>
    {
        if (App.Core is null || recovery is null || Security is not { } security) return;
        Error = null;
        try
        {
            var credentials = await App.Core.PrepareRecovery(recovery, NewPassword, security);
            Issued = new IssuedSecrets(credentials.RecoveryCode, credentials.SecretKey);
            ClearPasswords();
            CommitStep = new CommitStep.SaveCredentials();
        }
        catch (Exception e)
        {
            Error = e.DisplayMessage();
        }
    });

    public Task Commit() => Working(async () =>
    {
        if (App.Core is null || recovery is null || !SavedConfirmed) return;
        Error = null;
        try
        {
            var committed = await App.Core.CompleteRecovery(recovery);
            DropPending();
            Issued = null;
            Notice = CredentialTexts.SecretStoreNotice(committed.SecretStoreFailure);
            CommitStep = null;
            Step = RecoveryStep.Finished;
            await App.DidUnlock();
        }
        catch (Exception e)
        {
            Handle(Tracker.Judge(e), " Nothing changed. Please start again.");
        }
    });

    public override void VaultLocked()
    {
        if (!IsWorking && Step == RecoveryStep.NewPassword)
        {
            Tracker.NoteLock();
            DropPending();
            Step = RecoveryStep.Code;
            Error = "NetKitty locked, so recovery has to start again. Nothing changed.";
            return;
        }
        base.VaultLocked();
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(Email) or nameof(RecoveryCode))
        {
            OnPropertyChanged(nameof(CodeIsValid));
            OnPropertyChanged(nameof(CanBegin));
        }
        if (e.PropertyName is nameof(NewPassword) or nameof(ConfirmPassword) or nameof(Security))
            OnPropertyChanged(nameof(CanChoosePassword));
    }
}
