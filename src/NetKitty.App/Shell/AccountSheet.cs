using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NetKitty.Logic.App;

namespace NetKitty.App.Shell;

/// Shows `AppModel.CredentialFlow` as a sheet: hidden while locked, and back after
/// unlocking with its pending object, as on the Mac.
public static class AccountDialogs
{
    static AccountSheet? showing;

    public static void Show(MainWindow window, AppModel model)
    {
        var flow = model.Phase == AppPhase.Locked ? null : model.CredentialFlow;
        if (showing is not null && showing.Flow == flow) return;
        if (showing is not null)
        {
            var old = showing;
            showing = null;
            window.Sheets.Close(old);
        }
        if (flow is null) return;
        showing = new AccountSheet(model, flow);
        window.Sheets.Show(showing, flow is SignInFlow ? 460 : 520);
    }
}

/// One credential flow, step by step: sign-in, registration, recovery, password change.
/// As SignInSheet, RegisterSteps, RecoverSteps and ChangePasswordSteps on the Mac.
public sealed class AccountSheet : UserControl, ISheetContent
{
    readonly AppModel app;
    public CredentialFlow Flow { get; }

    readonly StackPanel body = new() { Spacing = 14 };
    readonly TextBlock error = Form.Error();
    readonly ProgressRing working = new() { Width = 16, Height = 16, IsActive = false };
    readonly StackPanel buttons = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
    Button? confirm;
    Func<bool> canConfirm = () => true;
    TextBlock? problem;
    Func<string?> problemText = () => null;
    string shape = "";

    public AccountSheet(AppModel app, CredentialFlow flow)
    {
        this.app = app;
        Flow = flow;
        AutomationProperties.SetAutomationId(this, flow switch
        {
            SignInFlow => "signInSheet",
            RegisterFlow => "registerSheet",
            RecoveryFlow => "recoverSheet",
            _ => "changePasswordSheet",
        });
        var foot = new Grid { ColumnSpacing = 8 };
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(buttons, 1);
        foot.Children.Add(working);
        foot.Children.Add(buttons);
        Content = Form.Stack(16, body, error, foot);
        flow.PropertyChanged += OnFlowChanged;
        Build();
        if (flow is RegisterFlow register) _ = register.LoadServer();
    }

    public bool CanDismiss => !Flow.HoldsPendingChange;

    public void Dismissed() => Flow.PropertyChanged -= OnFlowChanged;

    void OnFlowChanged(object? sender, PropertyChangedEventArgs e) => DispatcherQueue.TryEnqueue(() =>
    {
        // Rebuild only when the step changes, so that typing never loses a field.
        if (Shape() != shape) Build();
        else Refresh();
    });

    void Refresh()
    {
        Form.SetError(error, Flow.Error);
        working.IsActive = Flow.IsWorking;
        if (confirm is not null) confirm.IsEnabled = canConfirm() && !Flow.IsWorking;
        if (problem is not null)
        {
            var text = problemText();
            problem.Text = text ?? "";
            problem.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// What decides the layout: the step, and the questions a flow can ask.
    string Shape() => Flow switch
    {
        SignInFlow s => $"signin:{s.VaultExists}:{s.KdfChanged}:{s.ShowSecretKey}:{s.Finished}",
        RegisterFlow r => $"register:{r.Step}:{r.CommitStep}:{r.NeedsVaultRemoval}:{r.Notice}:{r.NeedsInvite}:{r.Closed}:{r.ResendNotice}",
        RecoveryFlow r => $"recover:{r.Step}:{r.CommitStep}:{r.NeedsVaultRemoval}:{r.Notice}",
        ChangePasswordFlow c => $"password:{c.Step}:{c.CommitStep}:{c.Notice}",
        _ => "",
    };

    void Build()
    {
        shape = Shape();
        body.Children.Clear();
        buttons.Children.Clear();
        confirm = null;
        problem = null;
        problemText = () => null;
        canConfirm = () => true;
        switch (Flow)
        {
            case SignInFlow s: BuildSignIn(s); break;
            case RegisterFlow r: BuildRegister(r); break;
            case RecoveryFlow r: BuildRecovery(r); break;
            case ChangePasswordFlow c: BuildChangePassword(c); break;
        }
        Refresh();
    }

    void Close() => app.Dismiss(Flow);

    void Buttons(string confirmText, Func<Task> run, Func<bool> enabled, string cancel = "Cancel", Action? onCancel = null, bool destructive = false)
    {
        buttons.Children.Add(Form.Button(cancel, onCancel ?? Close, "sheetCancel"));
        confirm = destructive
            ? Form.Button(confirmText, () => _ = run(), "sheetConfirm", "NkDangerButtonStyle")
            : Form.Primary(confirmText, () => _ = run());
        canConfirm = enabled;
        buttons.Children.Add(confirm);
    }

    void Problem(Func<string?> text)
    {
        problem = new TextBlock { Style = Form.Style("NkErrorTextStyle") };
        problemText = text;
        body.Children.Add(problem);
    }

    // Sign in

    void BuildSignIn(SignInFlow flow)
    {
        if (flow.VaultExists)
        {
            LocalVaultQuestion("Sign In",
                "Keep Items, Leave Old Account",
                "Keeping the items won’t let you sign in here: signing in to an existing account is still refused while a vault is on this PC. You could then create a new account with them.",
                flow.Detach, flow.RemoveVaultAndSignIn, () => flow.VaultExists = false);
            return;
        }
        if (flow.KdfChanged)
        {
            body.Children.Add(Form.Title("This account’s sign-in settings changed"));
            body.Children.Add(Form.Text(CredentialTexts.KdfChangedText));
            Buttons("I Changed It", flow.AcceptKdfChangeAndSignIn, () => true, onCancel: () => flow.KdfChanged = false);
            return;
        }
        body.Children.Add(Form.Title(flow.Header));
        body.Children.Add(Form.Field("Email", flow.Email, v => flow.Email = v, "email"));
        body.Children.Add(Form.Secret("Password", flow.Password, v => flow.Password = v, "password"));
        if (flow.ShowSecretKey)
        {
            body.Children.Add(Form.Secret("Secret key (NK1-…)", flow.SecretKey, v => flow.SecretKey = v, "secretKey"));
            Problem(() => flow.SecretKeyProblem ? "That doesn’t look like a secret key." : null);
        }
        else
        {
            var link = Form.Button("I have a secret key", () => flow.ShowSecretKey = true, "haveSecretKey", "NkLinkButtonStyle");
            link.HorizontalAlignment = HorizontalAlignment.Left;
            body.Children.Add(link);
        }
        Buttons("Sign In", flow.Submit, () => flow.CanSubmit);
    }

    /// `LocalVaultExists`, in words the user can decide on.
    void LocalVaultQuestion(string action, string? detachTitle, string detachNote, Func<Task> detach, Func<Task> remove, Action cancel)
    {
        var canDetach = detachTitle is not null && app.Status?.Unlocked == true;
        body.Children.Add(Form.Title("This PC already has a vault"));
        body.Children.Add(Form.Text(CredentialTexts.LocalVaultText + (canDetach ? " " + detachNote : "")));
        buttons.Children.Add(Form.Button("Cancel", cancel, "sheetCancel"));
        if (canDetach) buttons.Children.Add(Form.Button(detachTitle!, () => _ = detach(), "keepItems"));
        buttons.Children.Add(Form.Button($"Remove Vault and {action}", () => _ = remove(), "removeVaultAnd", "NkDangerButtonStyle"));
    }

    // The steps every flow shares after its details

    void CommitSteps(NewPasswordFlow flow, CommitStep step, string? note, string confirmText, Func<Task> commit, Action discard)
    {
        switch (step)
        {
            case CommitStep.SaveCredentials:
                body.Children.Add(Form.Title("Save these now"));
                body.Children.Add(Form.Text(CredentialTexts.SecretsWarning));
                if (flow.Issued?.RecoveryCode is { } code) body.Children.Add(Form.SecretRow("Recovery code", code, "recoveryCode"));
                if (flow.Issued?.SecretKey is { } key)
                {
                    body.Children.Add(Form.SecretRow("Secret key", key, "issuedSecretKey"));
                    body.Children.Add(Form.Note("You’ll need the secret key to sign in on another device."));
                }
                body.Children.Add(Form.Check("I’ve saved these somewhere safe", flow.SavedConfirmed, v => flow.SavedConfirmed = v, "secretsSaved"));
                if (note is not null) body.Children.Add(Form.Note(note));
                Buttons(confirmText, commit, () => flow.SavedConfirmed, onCancel: discard);
                if (confirm is not null) AutomationProperties.SetAutomationId(confirm, "secretsDone");
                break;
            case CommitStep.RetryCommit:
                body.Children.Add(Form.Title("We couldn’t confirm that"));
                body.Children.Add(Form.Text(CredentialTexts.RetryText));
                RetryButtons(flow, commit);
                break;
            case CommitStep.WaitAndRetry wait:
                body.Children.Add(Form.Title("Try again shortly"));
                body.Children.Add(Form.Text(RateLimit.Message(wait.RetryAfter)));
                body.Children.Add(Form.Text(CredentialTexts.WaitText));
                RetryButtons(flow, commit);
                break;
            case CommitStep.CheckBySigningIn:
                body.Children.Add(Form.Title("Try signing in"));
                body.Children.Add(Form.Text(CredentialTexts.CheckText));
                // The flow holds no change any more, so the sign-in takes its place.
                buttons.Children.Add(Form.Primary("Sign In…", () => app.CredentialFlow = flow.CheckBySigningIn(), "checkSignIn"));
                break;
        }
    }

    void RetryButtons(NewPasswordFlow flow, Func<Task> commit)
    {
        var stop = Form.Button("Stop Trying", flow.StopTrying, "stopTrying");
        ToolTipService.SetToolTip(stop, "Find out later by signing in with what you saved.");
        buttons.Children.Add(stop);
        confirm = Form.Primary("Try Again", () => _ = commit(), "retryCommit");
        buttons.Children.Add(confirm);
    }

    /// Says why a finished flow needs a word, or closes at once if it doesn't.
    void Finished(string? notice, Action done)
    {
        if (notice is null)
        {
            DispatcherQueue.TryEnqueue(() => done());
            return;
        }
        body.Children.Add(Form.Title("Done"));
        body.Children.Add(Form.Text(notice));
        buttons.Children.Add(Form.Primary("OK", done, "sheetDone"));
    }

    // Registration

    void BuildRegister(RegisterFlow flow)
    {
        if (flow.NeedsVaultRemoval)
        {
            LocalVaultQuestion("Continue", "Keep Items and Create Account",
                "You can keep every item instead, and register them under this new address. They leave the old account behind.",
                flow.DetachAndPrepare, flow.RemoveVaultAndPrepare, () => flow.NeedsVaultRemoval = false);
            return;
        }
        Action close = () => _ = flow.Close();
        switch (flow.Step)
        {
            case RegisterStep.Details:
                body.Children.Add(Form.Title($"Create an account on {app.ServerUrl}"));
                body.Children.Add(Form.Field("Email", flow.Email, v => flow.Email = v, "email"));
                body.Children.Add(Form.Secret("Password", flow.NewPassword, v => flow.NewPassword = v, "password"));
                body.Children.Add(Form.Secret("Confirm password", flow.ConfirmPassword, v => flow.ConfirmPassword = v, "confirmPassword"));
                if (flow.NeedsInvite) body.Children.Add(Form.Field("Invite code", flow.InviteCode, v => flow.InviteCode = v, "inviteCode"));
                Problem(() => flow.DetailsProblem);
                body.Children.Add(Form.Header("How your vault is protected"));
                body.Children.Add(Form.SecurityPicker(flow.Security, v => flow.Security = v));
                if (flow.Closed) body.Children.Add(new TextBlock { Text = "This server is not accepting new accounts.", Style = Form.Style("NkErrorTextStyle") });
                Buttons("Create Account", flow.Prepare, () => flow.CanSubmit, onCancel: close);
                break;
            case RegisterStep.Commit when flow.CommitStep is { } step:
                CommitSteps(flow, step, flow.UsesSecretKey ? RegisterFlow.SecretKeyNote : null, "Finish", flow.Commit, close);
                break;
            case RegisterStep.VerifyEmail:
                body.Children.Add(Form.Title("Confirm your email"));
                body.Children.Add(Form.Field("Token", flow.VerificationToken, v => flow.VerificationToken = v, "verificationToken"));
                body.Children.Add(Form.Note("Enter the token from the email this server sent you. If you opened the link in it instead, close this and sign in."));
                if (flow.UsesSecretKey) body.Children.Add(Form.Note(RegisterFlow.VerificationSecretKeyNote));
                var different = Form.Button("Use a Different Address", () => _ = flow.UseDifferentAddress(), "differentAddress");
                ToolTipService.SetToolTip(different, "Your items stay on this PC, and the old address is left behind.");
                body.Children.Add(Form.Row(8, Form.Button("Resend Email", () => _ = flow.ResendVerification(), "resendVerification"), different));
                if (flow.ResendNotice is { } notice) body.Children.Add(Form.Note(notice));
                Buttons("Confirm", flow.Verify, () => flow.VerificationToken.Trim().Length > 0, onCancel: close);
                break;
            case RegisterStep.EnterSecretKey:
                body.Children.Add(Form.Title("Your email is confirmed"));
                body.Children.Add(Form.Secret("Secret key (NK1-…)", flow.SecretKey, v => flow.SecretKey = v, "secretKey"));
                body.Children.Add(Form.Note("Type the secret key you saved when you created the account. This is your first sign-in, so this PC doesn’t have it yet. It keeps the key from here on."));
                Buttons("Sign In", flow.FinishWithSecretKey, () => flow.CanFinishWithSecretKey, onCancel: close);
                break;
            case RegisterStep.Finished:
                Finished(flow.Notice, Close);
                break;
        }
    }

    // Recovery

    void BuildRecovery(RecoveryFlow flow)
    {
        if (flow.NeedsVaultRemoval)
        {
            LocalVaultQuestion("Recover", "Keep Items, Leave Old Account",
                "Keeping the items won’t let you recover here: recovery is still refused while a vault is on this PC. You could then create a new account with them.",
                flow.Detach, flow.RemoveVaultAndBegin, () => flow.NeedsVaultRemoval = false);
            return;
        }
        switch (flow.Step)
        {
            case RecoveryStep.Code:
                body.Children.Add(Form.Title("Recover your account"));
                body.Children.Add(Form.Field("Email", flow.Email, v => flow.Email = v, "email"));
                body.Children.Add(Form.Secret("Recovery code", flow.RecoveryCode, v => flow.RecoveryCode = v, "recoveryCodeField"));
                body.Children.Add(Form.Note("This is the code you saved when you created the account."));
                Buttons("Continue", flow.Begin, () => flow.CanBegin);
                break;
            case RecoveryStep.NewPassword:
                body.Children.Add(Form.Title("Choose a new password"));
                body.Children.Add(Form.Secret("New password", flow.NewPassword, v => flow.NewPassword = v, "password"));
                body.Children.Add(Form.Secret("Confirm password", flow.ConfirmPassword, v => flow.ConfirmPassword = v, "confirmPassword"));
                Problem(() => flow.PasswordProblem);
                body.Children.Add(Form.Header("How your vault is protected"));
                body.Children.Add(Form.SecurityPicker(flow.Security, v => flow.Security = v));
                Buttons("Continue", flow.Prepare, () => flow.CanChoosePassword);
                break;
            case RecoveryStep.Commit when flow.CommitStep is { } step:
                CommitSteps(flow, step, "Your old recovery code stops working once you finish.", "Finish Recovery", flow.Commit, Close);
                break;
            case RecoveryStep.Finished:
                body.Children.Add(new FontIcon { Glyph = "", FontSize = 36, Foreground = Form.Brush("NkAccentSuccessBrush"), HorizontalAlignment = HorizontalAlignment.Center });
                var title = Form.Title("Your account is recovered");
                title.HorizontalAlignment = HorizontalAlignment.Center;
                body.Children.Add(title);
                body.Children.Add(Form.Note("Every other device has been signed out."));
                if (flow.Notice is { } notice) body.Children.Add(Form.Text(notice));
                buttons.Children.Add(Form.Primary("Done", Close, "sheetDone"));
                break;
        }
    }

    // Password change

    void BuildChangePassword(ChangePasswordFlow flow)
    {
        switch (flow.Step)
        {
            case ChangePasswordStep.Details:
                body.Children.Add(Form.Title("Change password"));
                body.Children.Add(Form.Secret("Current password", flow.CurrentPassword, v => flow.CurrentPassword = v, "currentPassword"));
                body.Children.Add(Form.Secret("New password", flow.NewPassword, v => flow.NewPassword = v, "password"));
                body.Children.Add(Form.Secret("Confirm password", flow.ConfirmPassword, v => flow.ConfirmPassword = v, "confirmPassword"));
                Problem(() => flow.PasswordProblem);
                body.Children.Add(Form.Header("How your vault is protected"));
                body.Children.Add(Form.SecurityPicker(flow.Security, v => flow.Security = v));
                body.Children.Add(Form.Note(flow.Security is null
                    ? "NetKitty doesn’t know which one this account uses, so choose. If you use a secret key today, Password only stops using it."
                    : "This starts on what your account uses now. Password only stops using a secret key."));
                Buttons("Change Password", flow.Prepare, () => flow.CanSubmit);
                break;
            case ChangePasswordStep.Commit when flow.CommitStep is { } step:
                CommitSteps(flow, step, "Bring this key to every new device.", "Finish", flow.Commit, Close);
                break;
            case ChangePasswordStep.Finished:
                Finished(flow.Notice, Close);
                break;
        }
    }
}
