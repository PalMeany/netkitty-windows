using NetKitty.Core.Ffi;
using NetKitty.Logic.Vault;
using Xunit;
using Xunit.Abstractions;

namespace NetKitty.Tests.Vault;

public class SecurityKeyTests(ITestOutputHelper output)
{
    static SecurityKeyRequest SignIn(uint? jump = null) =>
        new(SecurityKeyPurpose.SignIn, "db.example.com", 2222, "deploy", jump, "SHA256:key");

    [Fact]
    public async Task AsksForThePinAndPassesTheAnswerOn()
    {
        var prompts = new SecurityKeyPrompts();
        var asked = prompts.RequestPin(SignIn(), retry: false);
        Assert.IsType<SecurityKeyPrompt.Pin>(prompts.Current);
        Assert.Equal("To sign in to deploy@db.example.com:2222.", prompts.Current!.PurposeText);
        prompts.AnswerPin("1234");
        Assert.Equal("1234", await asked);
        Assert.Null(prompts.Current);

        var second = prompts.RequestPin(SignIn(0), retry: true);
        var third = prompts.RequestPin(SignIn(), retry: false);
        Assert.Null(await second); // a second ask cancels the first
        prompts.Cancel();
        Assert.Null(await third);
    }

    [Fact]
    public void TouchShowsUntilTheCoreSaysItIsDone()
    {
        var prompts = new SecurityKeyPrompts();
        var cancelled = false;
        prompts.OnCancelTouch = () => cancelled = true;
        prompts.OnTouchNeeded(new SecurityKeyRequest(SecurityKeyPurpose.Generate, null, null, null, null, null));
        Assert.Equal("To make a new key on it.", prompts.Current!.PurposeText);
        prompts.OnTouchFinished();
        Assert.Null(prompts.Current);
        prompts.OnTouchNeeded(SignIn(1));
        Assert.Equal("To sign in to jump host 2, deploy@db.example.com:2222.", prompts.Current!.PurposeText);
        prompts.Cancel();
        Assert.True(cancelled);
    }

    [Fact]
    public void SaysWhetherThisCoreSupportsSecurityKeys() =>
        output.WriteLine($"securityKeysSupported = {SecurityKeyPrompts.Supported}");
}
