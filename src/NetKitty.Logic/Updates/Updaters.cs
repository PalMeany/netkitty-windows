using Velopack;

namespace NetKitty.Logic.Updates;

public enum UpdaterKind
{
    /// Installed by NetKitty-Setup.exe: updates download in the background and install on
    /// restart.
    Installed,
    /// NetKitty-Portable.exe, or any copy not installed by Setup: it can say that a newer
    /// version is out, and the user downloads it.
    NotifyOnly,
    /// No updates at all (tests).
    None,
}

/// A newer release the feed offers. `Handle` is the updater's own (Velopack's UpdateInfo).
public sealed record AvailableUpdate(string Version, object? Handle = null);

/// What the Updates card drives. `VelopackUpdater` in an installed app, `FeedOnlyUpdater`
/// otherwise; tests pass a fake.
public interface IUpdater
{
    UpdaterKind Kind { get; }
    string CurrentVersion { get; }
    /// A downloaded update that installs when the app restarts.
    string? PendingVersion { get; }
    /// The newest release, if it is newer than this one. Throws when the feed can't be read
    /// or doesn't verify.
    Task<AvailableUpdate?> CheckAsync(CancellationToken cancel = default);
    /// Downloads and verifies it (Installed only).
    Task DownloadAsync(AvailableUpdate update, Action<int> progress, CancellationToken cancel = default);
    /// Starts the updater, which waits for this process to exit, installs the pending update
    /// and starts NetKitty again. The app quits right after.
    void ApplyOnExit();
}

/// The installed app: Velopack's UpdateManager on the signed feed.
public sealed class VelopackUpdater(UpdateManager manager) : IUpdater
{
    public UpdaterKind Kind => UpdaterKind.Installed;
    public string CurrentVersion => manager.CurrentVersion?.ToString() ?? "";
    public string? PendingVersion => manager.UpdatePendingRestart?.Version?.ToString();

    public async Task<AvailableUpdate?> CheckAsync(CancellationToken cancel = default)
    {
        var info = await manager.CheckForUpdatesAsync();
        return info is null ? null : new AvailableUpdate(info.TargetFullRelease.Version.ToString(), info);
    }

    public Task DownloadAsync(AvailableUpdate update, Action<int> progress, CancellationToken cancel = default) =>
        manager.DownloadUpdatesAsync((UpdateInfo)update.Handle!, progress, cancel);

    public void ApplyOnExit()
    {
        if (manager.UpdatePendingRestart is { } pending)
            manager.WaitExitThenApplyUpdates(pending, silent: true, restart: true);
    }
}

/// A copy Setup did not install: reads the same signed feed and says when there is a newer
/// release. It never downloads or replaces anything.
public sealed class FeedOnlyUpdater(SignedFeedSource source, string currentVersion) : IUpdater
{
    public UpdaterKind Kind => UpdaterKind.NotifyOnly;
    public string CurrentVersion => currentVersion;
    public string? PendingVersion => null;

    public async Task<AvailableUpdate?> CheckAsync(CancellationToken cancel = default)
    {
        var feed = await source.GetVerifiedFeed(cancel: cancel);
        return Newest(feed.Assets ?? [], currentVersion) is { } newest ? new AvailableUpdate(newest.ToString()) : null;
    }

    /// The newest full release of NetKitty in the feed that is newer than `current`.
    public static SemanticVersion? Newest(IEnumerable<VelopackAsset> assets, string current)
    {
        if (!SemanticVersion.TryParse(current, out var mine)) return null;
        var newest = assets
            .Where(a => a.Type == VelopackAssetType.Full && string.Equals(a.PackageId, UpdateChannel.PackageId, StringComparison.OrdinalIgnoreCase))
            .Select(a => a.Version)
            .Where(v => v is not null)
            .OrderByDescending(v => v)
            .FirstOrDefault();
        return newest is not null && newest > mine ? newest : null;
    }

    public Task DownloadAsync(AvailableUpdate update, Action<int> progress, CancellationToken cancel = default) =>
        throw new NotSupportedException("this copy of NetKitty doesn’t update itself");

    public void ApplyOnExit() { }
}

/// No updates (tests, and anywhere the feed can't be reached by design).
public sealed class NoUpdater(string currentVersion = "dev") : IUpdater
{
    public UpdaterKind Kind => UpdaterKind.None;
    public string CurrentVersion => currentVersion;
    public string? PendingVersion => null;
    public Task<AvailableUpdate?> CheckAsync(CancellationToken cancel = default) => Task.FromResult<AvailableUpdate?>(null);
    public Task DownloadAsync(AvailableUpdate update, Action<int> progress, CancellationToken cancel = default) => Task.CompletedTask;
    public void ApplyOnExit() { }
}

public static class Updaters
{
    /// The updater for this process: Velopack's when Setup installed it, otherwise one that
    /// only reads the feed. `version` is the app's own (About's).
    public static IUpdater ForThisProcess(string version)
    {
        var source = SignedFeedSource.ForNetKitty();
        try
        {
            var manager = new UpdateManager(source);
            if (manager.IsInstalled) return new VelopackUpdater(manager);
        }
        catch
        {
            // Not installed by Velopack (a portable or development copy): read the feed only.
        }
        return new FeedOnlyUpdater(source, version);
    }
}
