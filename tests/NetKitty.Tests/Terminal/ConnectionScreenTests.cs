using NetKitty.Core.Ffi;
using NetKitty.Logic.Terminal;
using Xunit;
using S = NetKitty.Logic.Terminal.ConnectionScreen;

namespace NetKitty.Tests.Terminal;

public class ConnectionScreenTests
{
    static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-06T10:00:00Z");

    [Fact]
    public void StepsFollowTheLog()
    {
        var log = ConnectionLog.Begin("192.0.2.1", Now);
        Assert.Equal([S.StepState.Current, S.StepState.Pending, S.StepState.Pending, S.StepState.Pending],
            S.StepsFor(log, false).Select(s => s.State));
        log = log.AuthPrompt("a password", null, Now);
        Assert.Equal([S.StepState.Done, S.StepState.Done, S.StepState.Current, S.StepState.Pending],
            S.StepsFor(log, false).Select(s => s.State));
        var failed = S.StepsFor(log.Fail("nope", Now), true);
        Assert.Equal(S.StepState.Failed, failed[2].State);
        Assert.Equal(S.Glyphs.Fail, failed[2].Glyph);
        var done = S.StepsFor(log.Connected(Now).Opened("The shell", Now), false);
        Assert.All(done, s => Assert.Equal(S.StepState.Done, s.State));
        Assert.Equal(["Connect", "Host key", "Sign in", "Open"], done.Select(s => s.Title));
    }

    [Fact]
    public void ServerTextIsCleanedAndLabelled()
    {
        var request = new AuthPromptRequest(AuthPromptKind.KeyboardInteractive, "192.0.2.1", 2222, "deploy",
            "Duo‮", "Press\u001b[2J 1", [new AuthPromptField("", false), new AuthPromptField("Code:\n", true)]);
        Assert.Equal("deploy@192.0.2.1:2222", S.AuthTarget(request));
        Assert.Equal("Answer", S.FieldLabel(request, request.Fields[0]));
        Assert.Equal("Code:", S.FieldLabel(request, request.Fields[1]));
        Assert.Equal(("Duo", "Press[2J 1"), S.ServerText(request));
        Assert.Equal("W", S.Initial(" web"));
        Assert.Equal("?", S.Initial(""));
    }
}

public class TerminalChromeTests
{
    [Fact]
    public void ChromeComesFromTheThemeAndStaysReadable()
    {
        var dark = TerminalChrome.Derive(TerminalTheme.Named("netkitty-dark")!);
        Assert.True(dark.IsDark);
        Assert.Equal(0x151728u, dark.Terminal);
        Assert.True(TerminalChrome.Contrast(dark.Text, dark.Background) >= 4.5);
        Assert.Equal(0xFFFFFFu, TerminalChrome.Mix(0x000000, 0xFFFFFF, 1));
        Assert.Equal(0x808080u, TerminalChrome.Mix(0x000000, 0xFFFFFF, 0.5016));
        foreach (var theme in TerminalTheme.Catalog)
            Assert.True(TerminalChrome.Contrast(TerminalChrome.Derive(theme).Text, TerminalChrome.Derive(theme).Background) >= 4.5, theme.Id);
    }
}
