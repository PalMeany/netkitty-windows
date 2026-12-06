using NetKitty.Core.Ffi;
using NetKitty.Logic.App;
using Xunit;

namespace NetKitty.Tests.App;

/// The flows' rules without a server: no test here reaches the network.
public class AccountFlowsTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("nk-acct-").FullName;
    readonly List<AppModel> apps = new();

    public void Dispose()
    {
        // Windows keeps an open database locked: close every core before the folder goes.
        apps.ForEach(a => a.Dispose());
        Directory.Delete(dir, true);
    }

    AppModel NewApp()
    {
        var app = new AppModel(new AppEnvironment { DataDirectory = dir, SecretStore = new MemorySecretStore() });
        apps.Add(app);
        app.Start();
        return app;
    }

    [Theory]
    [InlineData("name@example.com", true)]
    [InlineData("  name@example.com ", true)]
    [InlineData("Name <name@example.com>", false)]
    [InlineData("a@b@c", false)]
    [InlineData("@example.com", false)]
    [InlineData("name@", false)]
    [InlineData("na me@example.com", false)]
    public void AcceptsOnlyPlainAddresses(string email, bool plain)
    {
        Assert.Equal(plain, AccountEmail.IsPlain(email));
        Assert.Equal(plain, AccountEmail.Problem(email) is null);
    }

    [Fact]
    public void AnEmptyAddressIsNotAProblemYet() => Assert.Null(AccountEmail.Problem("  "));

    [Fact]
    public void ACommitThatMayHaveLandedIsNeverReadAsNothingChanged()
    {
        var tracker = new CommitTracker();
        Assert.IsType<CommitFailure.Retry>(tracker.Judge(new CoreException.CredentialChangeUnknown(true)));
        Assert.IsType<CommitFailure.SignInToCheck>(tracker.Judge(new CoreException.WrongCredentials()));
    }

    [Fact]
    public void AfterALockNothingIsSentAgain()
    {
        var tracker = new CommitTracker();
        tracker.NoteLock();
        Assert.IsType<CommitFailure.SignInToCheck>(tracker.Judge(new CoreException.CredentialChangeUnknown(true)));
    }

    [Fact]
    public void FailuresLeadToTheirSteps()
    {
        Assert.IsType<CommitStep.WaitAndRetry>(
            CommitFailure.From(new CoreException.Server(429, "rate_limited", "slow down", 30)).Step);
        Assert.Null(CommitFailure.From(new CoreException.WrongCredentials()).Step);
        Assert.IsType<CommitStep.CheckBySigningIn>(CommitFailure.From(new CoreException.CredentialChangeUnknown(false)).Step);
        Assert.Equal(LockOutcome.StartOver, LockOutcomes.For(new CommitStep.SaveCredentials()));
        Assert.Equal(LockOutcome.SignInToCheck, LockOutcomes.For(new CommitStep.RetryCommit()));
        Assert.Equal(LockOutcome.Untouched, LockOutcomes.For(null));
    }

    [Fact]
    public void RegistrationWantsAModeAndMatchingPasswords()
    {
        var flow = new RegisterFlow(NewApp()) { Email = "name@example.com" };
        flow.NewPassword = "correct horse battery staple 42";
        flow.ConfirmPassword = "correct horse battery staple 4";
        Assert.Equal("The passwords do not match.", flow.PasswordProblem);
        flow.ConfirmPassword = flow.NewPassword;
        Assert.Null(flow.PasswordProblem);
        Assert.False(flow.CanSubmit);
        flow.Security = AccountSecurity.Password;
        Assert.True(flow.CanSubmit);
        Assert.False(flow.HoldsPendingChange);
    }

    [Fact]
    public void AWeakPasswordSaysWhy()
    {
        var flow = new RegisterFlow(NewApp()) { NewPassword = "1234" };
        Assert.NotNull(flow.PasswordProblem);
        Assert.False(flow.CanSetPassword);
    }

    [Fact]
    public void ALockedRecoveryStartsAgain()
    {
        var flow = new RecoveryFlow(NewApp());
        Assert.False(flow.CodeIsValid);
        flow.VaultLocked();
        Assert.Equal(RecoveryStep.Code, flow.Step);
    }

    [Fact]
    public void AFlowHoldingAChangeIsNotReplaced()
    {
        var app = NewApp();
        var register = new RegisterFlow(app);
        Assert.True(app.Present(register));
        Assert.True(app.Present(new SignInFlow(app)));
        Assert.IsType<SignInFlow>(app.CredentialFlow);
        app.Dismiss();
        Assert.Null(app.CredentialFlow);
    }

    [Fact]
    public void SignInNeedsBothFieldsAndAPlausibleKey()
    {
        var flow = new SignInFlow(NewApp()) { Email = "a@b.c" };
        Assert.False(flow.CanSubmit);
        flow.Password = "secret";
        Assert.True(flow.CanSubmit);
        flow.ShowSecretKey = true;
        flow.SecretKey = "not a key";
        Assert.True(flow.SecretKeyProblem);
        Assert.False(flow.CanSubmit);
    }

    [Fact]
    public void ErrorsReadAsTheMacWords()
    {
        Assert.Equal("The vault is locked.", new CoreException.Locked().DisplayMessage());
        Assert.Equal("The server is busy. Try again in about 2 minutes.",
            new CoreException.Server(429, "rate_limited", "x", 120).DisplayMessage());
        Assert.Equal("The server rejected the password. It would also accept SSH key.",
            new CoreException.AuthFailed([SshAuthKind.Password], [SshAuthKind.PublicKey, SshAuthKind.Password], false).DisplayMessage());
        Assert.True(new CoreException.Cancelled().IsUserChoice());
    }
}
