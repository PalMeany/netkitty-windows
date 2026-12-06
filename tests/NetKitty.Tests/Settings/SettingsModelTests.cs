using NetKitty.Logic.App;
using NetKitty.Logic.Settings;
using Xunit;

namespace NetKitty.Tests.Settings;

public class SettingsModelTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("nk-settings-").FullName;
    readonly List<AppModel> apps = new();

    public void Dispose()
    {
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

    [Fact]
    public async Task ALocalVaultOffersAnAccount()
    {
        var app = NewApp();
        await app.CreateLocalVault();
        var account = new AccountSettingsModel(app);
        Assert.Equal(AccountSettingsModel.State.SignedOut, account.Shows);
        Assert.True(account.HasVault);
        await account.Load(); // no account: nothing to fetch, nothing sent
        Assert.Null(account.Account);
        Assert.Empty(account.Devices);
        Assert.Equal("This vault is only on this PC.", SyncStatusText.Line(app));
    }

    [Fact]
    public async Task RemovingTheVaultFromSettingsGoesBackToWelcome()
    {
        var app = NewApp();
        await app.CreateLocalVault();
        var account = new AccountSettingsModel(app);
        Assert.True(await account.RemoveVault());
        Assert.Equal(AppPhase.Welcome, app.Phase);
        Assert.False(account.HasVault);
    }

    [Fact]
    public void PagesHaveTitlesAndParse()
    {
        Assert.Equal("AI", SettingsPages.Title(SettingsPage.AI));
        Assert.Equal(SettingsPage.Shortcuts, SettingsPages.Parse("shortcuts"));
        Assert.Null(SettingsPages.Parse("nope"));
        Assert.All(Enum.GetValues<SettingsPage>(), p => Assert.NotEmpty(SettingsPages.Glyph(p)));
    }

    [Theory]
    [InlineData(0UL, "0 bytes")]
    [InlineData(999UL, "999 bytes")]
    [InlineData(1500UL, "1.5 KB")]
    [InlineData(2_000_000UL, "2 MB")]
    public void SizesReadAsFilesDo(ulong bytes, string text) => Assert.Equal(text, AccountSettingsModel.Size(bytes));

    [Fact]
    public void SyncTimesReadNaturally()
    {
        var now = DateTimeOffset.Now;
        Assert.Equal("just now", SyncStatusText.Ago(now.AddSeconds(-10), now));
        Assert.Equal("5 min ago", SyncStatusText.Ago(now.AddMinutes(-5), now));
        Assert.Equal("3 h ago", SyncStatusText.Ago(now.AddHours(-3), now));
    }

    [Fact]
    public void AnIntegrityWarningSaysWhatWasRefused()
    {
        Assert.Null(SyncStatusText.Integrity(null));
        Assert.Contains("2 replayed, 1 altered", SyncStatusText.Integrity(new IntegrityWarning(2, 1)));
    }
}
