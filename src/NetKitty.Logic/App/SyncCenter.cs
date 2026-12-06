using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.App;

/// A report showed the server replaying or altering data. It stays until dismissed, across
/// launches, because a later clean sync does not undo it.
public sealed record IntegrityWarning(ulong Replays, ulong Tampered, ulong UnreadableRows = 0, ulong VaultsRefused = 0)
{
    public bool IsEmpty => Replays == 0 && Tampered == 0 && UnreadableRows == 0 && VaultsRefused == 0;
}

/// What sync is doing, and anything the user has to know about it. As `SyncCenter` on the
/// Mac.
public sealed partial class SyncCenter : ObservableObject
{
    readonly IPreferenceStore preferences;

    [ObservableProperty] private bool isSyncing;
    [ObservableProperty] private LiveState? liveState;
    [ObservableProperty] private DateTimeOffset? lastSyncedAt;
    [ObservableProperty] private string? lastError;
    /// The server asked this device to slow down. That is not a failure, and sync comes back
    /// by itself.
    [ObservableProperty] private bool isPostponed;
    /// The server ended this device's session, and the last sync said so. Signing in may not
    /// be possible any more, if the account is gone, so this is what offers a way out.
    [ObservableProperty] private bool sessionEnded;
    [ObservableProperty] private SyncSummary? lastSummary;
    [ObservableProperty] private IntegrityWarning? integrityWarning;

    /// A sync failed because a team key rotated. Team sync takes the new key, then items
    /// sync again.
    public Action? OnStaleKey { get; set; }

    public SyncCenter(IPreferenceStore preferences)
    {
        this.preferences = preferences;
        var warning = new IntegrityWarning(
            (ulong)preferences.GetInt(PreferenceKeys.IntegrityReplays),
            (ulong)preferences.GetInt(PreferenceKeys.IntegrityTampered),
            (ulong)preferences.GetInt(PreferenceKeys.IntegrityUnreadableRows),
            (ulong)preferences.GetInt(PreferenceKeys.IntegrityVaultsRefused));
        if (!warning.IsEmpty) integrityWarning = warning;
    }

    public void Begin() => IsSyncing = true;

    public void Record(SyncSummary summary)
    {
        IsSyncing = false;
        LastSummary = summary;
        LastSyncedAt = DateTimeOffset.Now;
        LastError = null;
        SessionEnded = false;
        // A rate limit comes through here: what finished is stored, and the rest follows.
        IsPostponed = summary.RateLimited;
        if (summary.ReplaysRefused > 0 || summary.TamperedRefused > 0 || summary.UnreadableRows > 0 || summary.VaultsRefused > 0)
        {
            var old = IntegrityWarning ?? new IntegrityWarning(0, 0);
            // The last two come back on every sync, so adding them up would only inflate them.
            var warning = new IntegrityWarning(
                old.Replays + summary.ReplaysRefused,
                old.Tampered + summary.TamperedRefused,
                Math.Max(old.UnreadableRows, summary.UnreadableRows),
                Math.Max(old.VaultsRefused, summary.VaultsRefused));
            IntegrityWarning = warning;
            preferences.Set(PreferenceKeys.IntegrityReplays, (int)warning.Replays);
            preferences.Set(PreferenceKeys.IntegrityTampered, (int)warning.Tampered);
            preferences.Set(PreferenceKeys.IntegrityUnreadableRows, (int)warning.UnreadableRows);
            preferences.Set(PreferenceKeys.IntegrityVaultsRefused, (int)warning.VaultsRefused);
        }
        OnPropertyChanged(nameof(Problems));
    }

    public void Fail(string code, string message)
    {
        IsSyncing = false;
        IsPostponed = false;
        SessionEnded = SyncFailure.EndsSession(code);
        LastError = message;
        if (code == SyncFailure.StaleKey) OnStaleKey?.Invoke();
    }

    /// A rate limit thrown by a call. Whatever was showing is out of date, and this is
    /// nothing to alarm about.
    public void Postpone()
    {
        IsSyncing = false;
        IsPostponed = true;
        LastError = null;
    }

    public void SetLive(LiveState state) => LiveState = state;

    public void DismissIntegrityWarning()
    {
        IntegrityWarning = null;
        preferences.Remove(PreferenceKeys.IntegrityReplays);
        preferences.Remove(PreferenceKeys.IntegrityTampered);
        preferences.Remove(PreferenceKeys.IntegrityUnreadableRows);
        preferences.Remove(PreferenceKeys.IntegrityVaultsRefused);
    }

    /// Forgets what only made sense while unlocked. The integrity warning stays.
    public void Reset()
    {
        IsSyncing = false;
        LiveState = null;
        LastError = null;
        IsPostponed = false;
        SessionEnded = false;
        LastSummary = null;
        OnPropertyChanged(nameof(Problems));
    }

    /// Lines for the sidebar about changes still waiting.
    public IReadOnlyList<string> Problems
    {
        get
        {
            if (LastSummary is not { } summary) return [];
            var lines = new List<string>();
            if (summary.QuotaExceeded) lines.Add("The account is full. Some changes are waiting to upload.");
            if (summary.Oversized > 0) lines.Add($"{summary.Oversized} items are too large for this server.");
            if (summary.Rejected > 0) lines.Add($"The server refused {summary.Rejected} items. They are still pending.");
            return lines;
        }
    }
}

/// The `code` values of a failed sync that the app acts on.
public static class SyncFailure
{
    /// The core says this for as long as it runs, once the server ended the session.
    public const string SessionExpired = "session_expired";
    /// The same session after a restart: the core no longer knows why there are no tokens.
    public const string NotSignedIn = "not_signed_in";
    /// A team key rotated under the sync.
    public const string StaleKey = "stale_key";

    public static bool EndsSession(string code) => code is SessionExpired or NotSignedIn;

    /// The same names, for an error thrown by a call.
    public static string Code(Exception error) => error switch
    {
        CoreException.SessionExpired => SessionExpired,
        CoreException.NotSignedIn => NotSignedIn,
        CoreException.Server e => e.code,
        _ => "",
    };
}

/// `SyncDelegate`, called on a core thread; `post` brings each call to the UI thread.
public sealed class SyncBridge(SyncCenter center, Action changed, Action<Action> post) : SyncDelegate
{
    public void OnSynced(SyncSummary summary) => post(() =>
    {
        center.Record(summary);
        changed();
    });

    public void OnSyncFailed(string code, string message) => post(() => center.Fail(code, message));

    public void OnLiveState(LiveState state) => post(() => center.SetLive(state));
}
