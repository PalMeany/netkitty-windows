using NetKitty.Core.Ffi;
using NetKitty.Logic.Terminal;
using Xunit;

namespace NetKitty.Tests.Terminal;

/// The pool against a real core with a local vault: routes and startup input come from what
/// is saved.
public class PoolCoreTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("nk-pool-").FullName;
    NetKittyCore? core;

    public void Dispose()
    {
        core?.Dispose();
        Directory.Delete(dir, true);
    }

    async Task<ConnectionPool> Pool()
    {
        core = new NetKittyCore(Path.Combine(dir, "vault.db"), "test", ClientPlatform.Windows, new MemorySecretStore(), null, false);
        await core.CreateLocalVault();
        return new ConnectionPool { Core = core, Settings = new TerminalSettings(new MemoryPreferenceStore()) };
    }

    [Fact]
    public async Task EachProtocolHasItsRoute()
    {
        var pool = await Pool();
        var ssh = core!.SaveHost(TestData.Host("ssh", "192.0.2.1"));
        var telnet = core.SaveHost(TestData.Host("router", "192.0.2.2") with { Protocol = "telnet", TelnetPort = 2323 });
        var mosh = core.SaveHost(TestData.Host("mosh", "192.0.2.3") with { Protocol = "mosh" });
        var serial = core.SaveSerialHost(new SerialHostRecord(null, "console", "COM3", 115200));

        Assert.IsType<SessionRoute.Ssh>(pool.Route(ssh));
        var stream = Assert.IsType<SessionRoute.Stream>(pool.Route(telnet));
        Assert.Equal(StreamKind.Telnet, stream.Target.Kind);
        Assert.Equal("192.0.2.2:2323", stream.Target.LogTarget);
        Assert.Equal("telnet", stream.Target.History!.ProtocolName);
        Assert.IsType<SessionRoute.Unavailable>(pool.Route(mosh));
        var port = Assert.IsType<SessionRoute.Stream>(pool.Route(serial));
        Assert.Equal(StreamKind.Serial, port.Target.Kind);
        Assert.Equal("COM3 at 115200", port.Target.LogTarget);
    }

    [Fact]
    public async Task AHostsStartupSnippetIsTypedFirst()
    {
        var pool = await Pool();
        var snippet = core!.SaveSnippet(new SnippetRecord(null, "go", "cd /srv\n", [], false, ""));
        var host = core.SaveHost(TestData.Host("web", "192.0.2.1") with { StartupSnippetId = snippet });
        var blank = core.SaveSnippet(new SnippetRecord(null, "blank", "  \n", [], false, ""));
        var other = core.SaveHost(TestData.Host("db", "192.0.2.4") with { StartupSnippetId = blank });

        var tab = pool.Open(pool.Vault.Host(host)!);
        Assert.Equal("cd /srv\r"u8.ToArray(), tab.Focused.StartupInput);
        Assert.Equal("web", tab.Title);
        Assert.Equal(host, tab.Host?.Id);
        Assert.Null(pool.Open(pool.Vault.Host(other)!).Focused.StartupInput);
    }
}
