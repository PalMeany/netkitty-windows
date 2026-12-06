using NetKitty.Core.Ffi;
using NetKitty.Logic.App;
using NetKitty.Logic.Shell;
using Xunit;

namespace NetKitty.Tests;

public class AppModelTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("nk-app-").FullName;
    readonly List<AppModel> apps = new();

    public void Dispose()
    {
        // Windows keeps an open database locked: close every core before the folder goes.
        apps.ForEach(a => a.Dispose());
        Directory.Delete(dir, true);
    }

    AppModel NewApp(MemorySecretStore? secrets = null, IPreferenceStore? preferences = null)
    {
        var app = new AppModel(new AppEnvironment
        {
            DataDirectory = dir,
            SecretStore = secrets ?? new MemorySecretStore(),
            Preferences = preferences ?? new MemoryPreferences(),
        });
        apps.Add(app);
        return app;
    }

    [Fact]
    public async Task GoesFromWelcomeToUnlockedWithALocalVault()
    {
        var app = NewApp();
        app.Start();
        Assert.Equal(AppPhase.Welcome, app.Phase);
        var unlocked = 0;
        app.Unlocked += () => unlocked++;
        await app.CreateLocalVault();
        Assert.Equal(AppPhase.Unlocked, app.Phase);
        Assert.Equal(1, unlocked);
        Assert.False(app.IsSignedIn);
        Assert.False(app.AwaitingFirstVault);
        app.Core!.SaveHost(TestData.Host("web", "192.0.2.1"));
        app.Vault.Reload();
        Assert.Single(app.Vault.Hosts);
    }

    [Fact]
    public async Task LocksAndUnlocksAgain()
    {
        var app = NewApp();
        app.Start();
        await app.CreateLocalVault();
        var locking = 0;
        app.Locking += () => locking++;
        app.Lock();
        Assert.Equal(AppPhase.Locked, app.Phase);
        Assert.True(app.IsLocked);
        Assert.Equal(1, locking);
        app.Lock(); // already locked: nothing more
        Assert.Equal(1, locking);
        await app.Unlock();
        Assert.Equal(AppPhase.Unlocked, app.Phase);
        Assert.Null(app.UnlockError);
    }

    [Fact]
    public async Task ARestartFindsTheVaultLocked()
    {
        var secrets = new MemorySecretStore();
        var first = NewApp(secrets);
        first.Start();
        await first.CreateLocalVault();
        first.Dispose();

        var second = NewApp(secrets);
        second.Start();
        Assert.Equal(AppPhase.Locked, second.Phase);
        await second.Unlock();
        Assert.Equal(AppPhase.Unlocked, second.Phase);
    }

    [Fact]
    public async Task AMissingKeySaysSo()
    {
        var first = NewApp(new MemorySecretStore());
        first.Start();
        await first.CreateLocalVault();
        first.Dispose();

        var second = NewApp(new MemorySecretStore()); // another PC's store: no key
        second.Start();
        Assert.Equal(AppPhase.Locked, second.Phase);
        await second.Unlock();
        Assert.Equal(AppPhase.Locked, second.Phase);
        Assert.NotNull(second.UnlockError);
        Assert.True(second.KeyIsMissing);
    }

    [Fact]
    public async Task RemovingTheVaultClosesSessionsAndGoesBackToWelcome()
    {
        var app = NewApp();
        app.Start();
        await app.CreateLocalVault();
        app.Tabs.Add(new TabItem { Kind = TabKind.Terminal, Title = "web" });
        app.Recent.Record("h1");
        var removed = 0;
        app.VaultRemoved += () => removed++;
        await app.RemoveVaultFromDevice();
        Assert.Equal(AppPhase.Welcome, app.Phase);
        Assert.Empty(app.Tabs.Sessions);
        Assert.Empty(app.Recent.Ids);
        Assert.Equal(1, removed);
    }

    [Fact]
    public async Task TheIdleTimerLocks()
    {
        var app = NewApp();
        app.Start();
        await app.CreateLocalVault();
        app.AutoLock.Minutes = 5;
        app.AutoLock.MarkActive(DateTimeOffset.Now);
        app.AutoLock.Tick(DateTimeOffset.Now.AddMinutes(4));
        Assert.Equal(AppPhase.Unlocked, app.Phase);
        app.AutoLock.Tick(DateTimeOffset.Now.AddMinutes(6));
        Assert.Equal(AppPhase.Locked, app.Phase);
    }

    [Fact]
    public async Task ACommandCountsAsActivity()
    {
        var app = NewApp();
        app.Start();
        await app.CreateLocalVault();
        app.AutoLock.Minutes = 1;
        app.AutoLock.MarkActive(DateTimeOffset.Now.AddMinutes(-10));
        app.Commands.Register(ShortcutAction.NewTab, () => { });
        app.Commands.Perform(ShortcutAction.NewTab);
        app.AutoLock.Tick(DateTimeOffset.Now.AddSeconds(30));
        Assert.Equal(AppPhase.Unlocked, app.Phase);
    }

    [Fact]
    public void KeepsPreferencesAcrossRuns()
    {
        var path = Path.Combine(dir, "preferences.json");
        var first = NewApp(preferences: new FilePreferences(path));
        first.AutoLock.Minutes = 30;
        first.AutoLock.LockOnSleep = false;
        first.Appearance.Mode = AppearanceMode.Light;

        var second = NewApp(preferences: new FilePreferences(path));
        Assert.Equal(30, second.AutoLock.Minutes);
        Assert.False(second.AutoLock.LockOnSleep);
        Assert.Equal(AppearanceMode.Light, second.Appearance.Mode);
        Assert.False(second.Appearance.ForcesDark);
    }

    [Fact]
    public void DefaultsFollowTheMac()
    {
        var app = NewApp();
        Assert.Equal(15, app.AutoLock.Minutes);
        Assert.True(app.AutoLock.LockOnSleep);
        Assert.Equal(AppearanceMode.System, app.Appearance.Mode);
        Assert.Null(app.Appearance.ForcesDark);
        Assert.False(string.IsNullOrEmpty(app.ServerUrl));
    }

    [Fact]
    public void AnUnusableFolderIsUnavailableWithAReason()
    {
        var file = Path.Combine(dir, "not-a-folder");
        File.WriteAllText(file, "");
        var app = new AppModel(new AppEnvironment { DataDirectory = file, SecretStore = new MemorySecretStore() });
        apps.Add(app);
        app.Start();
        Assert.Equal(AppPhase.Unavailable, app.Phase);
        Assert.False(string.IsNullOrEmpty(app.UnavailableReason));
    }
}
