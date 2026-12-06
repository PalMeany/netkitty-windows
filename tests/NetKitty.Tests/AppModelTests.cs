using NetKitty.Core.Ffi;
using NetKitty.Logic.App;
using Xunit;

namespace NetKitty.Tests;

public class AppModelTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("nk-app-").FullName;
    public void Dispose() => Directory.Delete(dir, true);

    [Fact]
    public async Task GoesFromWelcomeToUnlockedWithALocalVault()
    {
        var app = new AppModel(new AppEnvironment { DataDirectory = dir, SecretStore = new MemorySecretStore() });
        app.Start();
        Assert.Equal(AppPhase.Welcome, app.Phase);
        await app.CreateLocalVault();
        Assert.Equal(AppPhase.Unlocked, app.Phase);
        app.Core!.SaveHost(TestData.Host("web", "192.0.2.1"));
        app.Vault.Reload();
        Assert.Single(app.Vault.Hosts);
    }
}
