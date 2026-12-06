using NetKitty.Logic.Vault;
using Xunit;

namespace NetKitty.Tests.Vault;

public class QuickConnectTests
{
    [Theory]
    [InlineData("user@host.example.com", "user", "host.example.com", 22)]
    [InlineData("user@host.example.com:2222", "user", "host.example.com", 2222)]
    [InlineData("192.0.2.1", null, "192.0.2.1", 22)]
    [InlineData("ssh nas", null, "nas", 22)]
    [InlineData("ssh -p 2200 -l admin box.lan", "admin", "box.lan", 2200)]
    [InlineData("[2001:db8::1]:2022", null, "2001:db8::1", 2022)]
    [InlineData("root@[2001:db8::1]", "root", "2001:db8::1", 22)]
    public void ParsesAddresses(string text, string? user, string host, int port)
    {
        var target = QuickConnectTarget.Parse(text);
        Assert.NotNull(target);
        Assert.Equal(user, target!.Username);
        Assert.Equal(host, target.Host);
        Assert.Equal(port, target.Port);
    }

    [Theory]
    [InlineData("nas")]
    [InlineData("ssh -o ProxyCommand=evil host.example.com")]
    [InlineData("host.example.com:0")]
    [InlineData("@host.example.com")]
    [InlineData("ssh -p x host.example.com")]
    [InlineData("rm -rf /")]
    [InlineData("")]
    public void RefusesWhatIsNotATarget(string text) => Assert.Null(QuickConnectTarget.Parse(text));

    [Fact]
    public void ABareNameCountsWhenNoSavedHostMatches() =>
        Assert.Equal("nas", QuickConnectTarget.Parse("nas", allowsBareName: true)?.Host);

    [Fact]
    public void ReadsKeyAgentAndJumps()
    {
        var target = QuickConnectTarget.Parse("ssh -A -i ~/key -J bastion,ops@gw:2222 deploy@web.internal")!;
        Assert.True(target.AgentForwarding);
        Assert.Equal("~/key", target.KeyPath);
        Assert.Equal([new QuickConnectTarget.Jump(null, "bastion"), new QuickConnectTarget.Jump("ops", "gw", 2222)], target.Jumps);
        Assert.Equal("ssh -A -J bastion,ops@gw:2222 deploy@web.internal", target.Command);
    }

    [Fact]
    public void TelnetAndMosh()
    {
        var telnet = QuickConnectTarget.Parse("telnet switch.lan 2323")!;
        Assert.Equal(QuickConnectTarget.TargetKind.Telnet, telnet.Kind);
        Assert.Equal(2323, telnet.Port);
        Assert.Equal("telnet switch.lan 2323", telnet.Command);
        Assert.Equal(23, QuickConnectTarget.Parse("telnet switch.lan")!.Port);
        Assert.Null(QuickConnectTarget.Parse("telnet user@switch.lan"));
        var mosh = QuickConnectTarget.Parse("mosh me@box.lan")!;
        Assert.Equal(QuickConnectTarget.TargetKind.Mosh, mosh.Kind);
        Assert.Equal("mosh me@box.lan", mosh.Command);
        Assert.Null(QuickConnectTarget.Parse("mosh --ssh=evil box.lan"));
    }

    [Fact]
    public void LabelLeavesOutTheDefaultPort()
    {
        Assert.Equal("me@host.example.com", QuickConnectTarget.Parse("me@host.example.com")!.Label);
        Assert.Equal("[2001:db8::1]:2022", QuickConnectTarget.Parse("[2001:db8::1]:2022")!.Label);
    }

    [Fact]
    public void JumpHostsMustBeSaved()
    {
        var hosts = new[]
        {
            Drafts.Host() with { Id = "1", Label = "bastion", Address = "203.0.113.1" },
            Drafts.Host() with { Id = "2", Label = "gw", Address = "gw.example.com", Port = 2222 },
        };
        var target = QuickConnectTarget.Parse("ssh -J bastion,gw.example.com:2222 web.internal")!;
        var (ids, problem) = target.JumpHostIds(hosts, _ => null);
        Assert.Null(problem);
        Assert.Equal(["1", "2"], ids!);
        var missing = QuickConnectTarget.Parse("ssh -J other web.internal")!;
        Assert.Contains("No saved host is other", missing.JumpHostIds(hosts, _ => null).Problem);
    }
}
