using NetKitty.Core.Ffi;
using NetKitty.Logic.App;
using Xunit;

namespace NetKitty.Tests.App;

public class SyncCenterTests
{
    static SyncSummary Summary(ulong replays = 0, ulong tampered = 0, ulong unreadable = 0, bool rateLimited = false,
        bool quota = false, ulong rejected = 0) =>
        new(Pulled: 1, Pushed: 0, ConflictsLocalWon: 0, ConflictsRemoteWon: 0, ReplaysRefused: replays,
            TamperedRefused: tampered, Oversized: 0, Rejected: rejected, QuotaExceeded: quota, Resynced: false,
            Reuploaded: 0, Reconciled: false, UnreadableRows: unreadable, VaultsRefused: 0,
            RateLimited: rateLimited, RetryAfterSecs: null);

    [Fact]
    public void AnIntegrityWarningAddsUpAndOutlivesTheRun()
    {
        var preferences = new MemoryPreferences();
        var sync = new SyncCenter(preferences);
        sync.Record(Summary(replays: 1, unreadable: 3));
        sync.Record(Summary(replays: 2, unreadable: 3));
        Assert.Equal(new IntegrityWarning(3, 0, 3, 0), sync.IntegrityWarning);
        sync.Reset();
        Assert.NotNull(sync.IntegrityWarning);
        Assert.Equal(new IntegrityWarning(3, 0, 3, 0), new SyncCenter(preferences).IntegrityWarning);
        sync.DismissIntegrityWarning();
        Assert.Null(new SyncCenter(preferences).IntegrityWarning);
    }

    [Fact]
    public void FailuresSayWhatTheyMean()
    {
        var sync = new SyncCenter(new MemoryPreferences());
        var stale = 0;
        sync.OnStaleKey = () => stale++;
        sync.Begin();
        sync.Fail(SyncFailure.SessionExpired, "ended");
        Assert.False(sync.IsSyncing);
        Assert.True(sync.SessionEnded);
        Assert.Equal("ended", sync.LastError);
        sync.Fail(SyncFailure.StaleKey, "rotated");
        Assert.Equal(1, stale);
        sync.Postpone();
        Assert.Null(sync.LastError);
        Assert.True(sync.IsPostponed);
        sync.Record(Summary(rateLimited: true, quota: true, rejected: 2));
        Assert.True(sync.IsPostponed);
        Assert.False(sync.SessionEnded);
        Assert.Equal(2, sync.Problems.Count);
    }

    [Fact]
    public void ErrorsMapToCodes()
    {
        Assert.Equal(SyncFailure.SessionExpired, SyncFailure.Code(new CoreException.SessionExpired()));
        Assert.Equal("", SyncFailure.Code(new InvalidOperationException()));
    }
}
