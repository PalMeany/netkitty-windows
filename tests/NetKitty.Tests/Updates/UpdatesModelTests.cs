using NetKitty.Logic.App;
using NetKitty.Logic.Updates;
using Xunit;

namespace NetKitty.Tests.Updates;

sealed class FakeUpdater(UpdaterKind kind = UpdaterKind.Installed) : IUpdater
{
    public UpdaterKind Kind => kind;
    public string CurrentVersion => "1.0.0";
    public string? PendingVersion { get; set; }
    public Func<AvailableUpdate?> Check { get; set; } = () => null;
    public Exception? DownloadError { get; set; }
    public int Checks { get; private set; }
    public int Downloads { get; private set; }
    public int Applied { get; private set; }

    public Task<AvailableUpdate?> CheckAsync(CancellationToken cancel = default)
    {
        Checks++;
        return Task.FromResult(Check());
    }

    public Task DownloadAsync(AvailableUpdate update, Action<int> progress, CancellationToken cancel = default)
    {
        Downloads++;
        if (DownloadError is not null) throw DownloadError;
        progress(50);
        progress(100);
        PendingVersion = update.Version;
        return Task.CompletedTask;
    }

    public void ApplyOnExit() => Applied++;
}

public class UpdatesModelTests
{
    [Fact]
    public void CheckingAutomaticallyIsOnByDefaultAndRemembered()
    {
        var preferences = new MemoryPreferences();
        var model = new UpdatesModel(new FakeUpdater(), preferences);
        Assert.True(model.CheckAutomatically);
        model.CheckAutomatically = false;
        Assert.False(new UpdatesModel(new FakeUpdater(), preferences).CheckAutomatically);
    }

    [Fact]
    public async Task ANewerReleaseDownloadsAndWaitsForARestart()
    {
        var updater = new FakeUpdater { Check = () => new AvailableUpdate("1.0.1") };
        var model = new UpdatesModel(updater, new MemoryPreferences());
        await model.CheckNow();
        Assert.Equal(UpdateState.Ready, model.State);
        Assert.Equal("1.0.1", model.AvailableVersion);
        Assert.Equal(100, model.Progress);
        Assert.True(model.CanRestart);
        Assert.False(model.CanCheck);
        Assert.Contains("1.0.1 is ready", model.Status);

        var restarts = 0;
        model.RestartRequested += () => restarts++;
        model.RestartToUpdate();
        Assert.Equal(1, restarts);
        model.ApplyAndQuit();
        Assert.Equal(1, updater.Applied);
    }

    [Fact]
    public async Task UpToDateSaysSo()
    {
        var model = new UpdatesModel(new FakeUpdater(), new MemoryPreferences(), now: () => new DateTimeOffset(2026, 12, 6, 14, 5, 0, TimeSpan.Zero));
        await model.CheckNow();
        Assert.Equal(UpdateState.UpToDate, model.State);
        Assert.Equal("NetKitty is up to date. Checked at 14:05.", model.Status);
        Assert.False(model.CanRestart);
        model.RestartToUpdate();
        model.ApplyAndQuit();
    }

    [Fact]
    public async Task ARefusedFeedIsReportedAndNothingDownloads()
    {
        var updater = new FakeUpdater { Check = () => throw new UpdateVerificationException(FeedSignature.Describe(FeedCheck.Invalid)) };
        var model = new UpdatesModel(updater, new MemoryPreferences());
        await model.CheckNow();
        Assert.Equal(UpdateState.Failed, model.State);
        Assert.StartsWith("The update was refused:", model.Status);
        Assert.Equal(0, updater.Downloads);
        Assert.True(model.CanCheck);
    }

    [Fact]
    public async Task APackageThatFailsItsHashIsNotOfferedForRestart()
    {
        var updater = new FakeUpdater
        {
            Check = () => new AvailableUpdate("1.0.1"),
            DownloadError = new UpdateVerificationException("NetKitty.App-1.0.1-full.nupkg is not the package the verified feed names"),
        };
        var model = new UpdatesModel(updater, new MemoryPreferences());
        await model.CheckNow();
        Assert.Equal(UpdateState.Failed, model.State);
        Assert.False(model.CanRestart);
    }

    [Fact]
    public async Task ASilentCheckOfflineStaysQuiet()
    {
        var updater = new FakeUpdater { Check = () => throw new HttpRequestException("No such host is known.") };
        var model = new UpdatesModel(updater, new MemoryPreferences());
        using var stop = new CancellationTokenSource();
        var loop = model.RunAutomaticChecks(stop.Token);
        stop.Cancel();
        await loop;
        Assert.Equal(1, updater.Checks);
        Assert.Equal("Couldn’t check for updates. NetKitty tries again later.", model.Status);
        await model.CheckNow();
        Assert.Equal("Couldn’t check for updates: No such host is known.", model.Status);
    }

    [Fact]
    public async Task TurnedOffMeansNoSilentCheck()
    {
        var updater = new FakeUpdater();
        var preferences = new MemoryPreferences();
        preferences.Set(UpdatesModel.CheckForUpdatesKey, false);
        var model = new UpdatesModel(updater, preferences);
        using var stop = new CancellationTokenSource();
        var loop = model.RunAutomaticChecks(stop.Token);
        stop.Cancel();
        await loop;
        Assert.Equal(0, updater.Checks);
        Assert.Equal(UpdateState.Idle, model.State);
    }

    [Fact]
    public async Task APortableCopyOnlySaysANewerVersionIsOut()
    {
        var updater = new FakeUpdater(UpdaterKind.NotifyOnly) { Check = () => new AvailableUpdate("1.0.1") };
        var model = new UpdatesModel(updater, new MemoryPreferences());
        await model.CheckNow();
        Assert.Equal(UpdateState.Available, model.State);
        Assert.Equal(0, updater.Downloads);
        Assert.Contains("netkitty.dev/download/windows", model.Status);
        Assert.False(model.CanRestart);
    }

    [Fact]
    public void AnUpdateDownloadedEarlierIsReadyAtOnce()
    {
        var model = new UpdatesModel(new FakeUpdater { PendingVersion = "1.0.1" }, new MemoryPreferences());
        Assert.Equal(UpdateState.Ready, model.State);
        Assert.True(model.CanRestart);
    }

    [Fact]
    public async Task WithoutAnUpdaterNothingHappens()
    {
        var model = new UpdatesModel(new NoUpdater(), new MemoryPreferences());
        Assert.Equal(UpdateState.Unavailable, model.State);
        Assert.False(model.CanCheck);
        await model.CheckNow();
        Assert.Equal(UpdateState.Unavailable, model.State);
    }

    [Fact]
    public void TheAppModelHasNoUpdaterInTests()
    {
        var model = new AppModel(new AppEnvironment { DataDirectory = Path.GetTempPath(), SecretStore = new MemorySecretStore() });
        Assert.Equal(UpdaterKind.None, model.Updates.Kind);
    }
}
