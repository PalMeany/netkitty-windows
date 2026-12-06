using NetKitty.Core.Ffi;
using Xunit;

namespace NetKitty.Tests;

/// The generated bindings against a real build of the core: a C# callback, a sync call, an
/// async call and a typed error all cross the FFI line.
public class CoreSmokeTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("nk-smoke-").FullName;

    public void Dispose() => Directory.Delete(dir, true);

    NetKittyCore NewCore(MemorySecretStore secrets) =>
        new(Path.Combine(dir, "vault.db"), "test", ClientPlatform.Windows, secrets, null, false);

    [Fact]
    public async Task SavesAndListsAHost()
    {
        var secrets = new MemorySecretStore();
        using var core = NewCore(secrets);
        await core.CreateLocalVault();
        var id = core.SaveHost(TestData.Host("db", "192.0.2.10"));
        var hosts = core.ListHosts();
        Assert.Contains(hosts, h => h.Id == id && h.Label == "db" && h.Port == 22);
        Assert.NotEmpty(secrets.Items); // the vault key went through the C# store
    }

    [Fact]
    public async Task AnAsyncCallFailsWithATypedError()
    {
        await Assert.ThrowsAnyAsync<CoreException>(() =>
            NetkittyFfiMethods.ValidateServer("http://127.0.0.1:9", false));
    }
}
