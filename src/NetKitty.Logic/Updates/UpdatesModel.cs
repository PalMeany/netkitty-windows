using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Logic.App;

namespace NetKitty.Logic.Updates;

public enum UpdateState
{
    /// Not checked in this run.
    Idle,
    Checking,
    UpToDate,
    Downloading,
    /// Downloaded and verified: installs on restart, or the next time NetKitty starts.
    Ready,
    /// A newer version is out, and this copy can't update itself (portable).
    Available,
    Failed,
    /// This build doesn't update.
    Unavailable,
}

/// Settings → About → Updates: checks the signed feed, downloads in the background, and
/// installs on restart. A silent check runs at start and then every few hours, unless
/// "Check for updates automatically" is off.
public sealed partial class UpdatesModel : ObservableObject
{
    public static readonly TimeSpan AutomaticInterval = TimeSpan.FromHours(6);
    /// Preference: "Check for updates automatically". On unless turned off.
    public const string CheckForUpdatesKey = "checkForUpdates";

    readonly IUpdater updater;
    readonly IPreferenceStore preferences;
    readonly Action<Action> post;
    readonly Func<DateTimeOffset> now;
    Task? running;

    [ObservableProperty] private UpdateState state;
    [ObservableProperty] private string status = "";
    [ObservableProperty] private int progress;
    [ObservableProperty] private string? availableVersion;
    [ObservableProperty] private DateTimeOffset? lastChecked;

    /// The app quits so the update can install. The app closes its windows (asking first
    /// if sessions are open) and calls `ApplyAndQuit` once they are closed.
    public event Action? RestartRequested;

    public UpdatesModel(IUpdater updater, IPreferenceStore preferences, Action<Action>? post = null, Func<DateTimeOffset>? now = null)
    {
        this.updater = updater;
        this.preferences = preferences;
        this.post = post ?? (action => action());
        this.now = now ?? (() => DateTimeOffset.Now);
        if (updater.Kind == UpdaterKind.None) Set(UpdateState.Unavailable);
        else if (updater.PendingVersion is { } pending)
        {
            AvailableVersion = pending;
            Set(UpdateState.Ready);
        }
        else Set(UpdateState.Idle);
    }

    public UpdaterKind Kind => updater.Kind;
    public string CurrentVersion => updater.CurrentVersion;
    public bool IsBusy => State is UpdateState.Checking or UpdateState.Downloading;
    public bool CanCheck => Kind != UpdaterKind.None && !IsBusy && State != UpdateState.Ready;
    public bool CanRestart => State == UpdateState.Ready;

    public bool CheckAutomatically
    {
        get => preferences.GetBool(CheckForUpdatesKey, true);
        set
        {
            if (value == CheckAutomatically) return;
            preferences.Set(CheckForUpdatesKey, value);
            OnPropertyChanged();
        }
    }

    /// The silent check at start, and the ones after it, while the app runs.
    public async Task RunAutomaticChecks(CancellationToken cancel)
    {
        try
        {
            while (!cancel.IsCancellationRequested)
            {
                if (CheckAutomatically) await Check(interactive: false, cancel);
                await Task.Delay(AutomaticInterval, cancel);
            }
        }
        catch (OperationCanceledException)
        {
            // The app is closing.
        }
    }

    /// "Check now".
    public Task CheckNow() => Check(interactive: true, CancellationToken.None);

    Task Check(bool interactive, CancellationToken cancel)
    {
        if (!CanCheck) return running ?? Task.CompletedTask;
        return running = CheckAndDownload(interactive, cancel);
    }

    async Task CheckAndDownload(bool interactive, CancellationToken cancel)
    {
        var before = State;
        Set(UpdateState.Checking);
        try
        {
            var update = await updater.CheckAsync(cancel);
            LastChecked = now();
            if (update is null)
            {
                AvailableVersion = null;
                Set(UpdateState.UpToDate);
                return;
            }
            AvailableVersion = update.Version;
            if (Kind != UpdaterKind.Installed)
            {
                Set(UpdateState.Available);
                return;
            }
            Progress = 0;
            Set(UpdateState.Downloading);
            await updater.DownloadAsync(update, percent => post(() =>
            {
                Progress = percent;
                if (State == UpdateState.Downloading) Set(UpdateState.Downloading);
            }), cancel);
            Set(UpdateState.Ready);
        }
        catch (OperationCanceledException)
        {
            Set(before);
        }
        catch (UpdateVerificationException error)
        {
            Set(UpdateState.Failed, $"The update was refused: {error.Message}");
        }
        catch (Exception error)
        {
            // A silent check that can't reach the server says so, quietly: it is the normal
            // state of a laptop offline.
            Set(UpdateState.Failed, interactive
                ? $"Couldn’t check for updates: {error.Message}"
                : "Couldn’t check for updates. NetKitty tries again later.");
        }
    }

    /// "Restart to update".
    public void RestartToUpdate()
    {
        if (CanRestart) RestartRequested?.Invoke();
    }

    /// Hands the pending update to the updater, which installs it once this process has
    /// exited and starts NetKitty again. Call it with the windows closed, then quit.
    public void ApplyAndQuit()
    {
        if (CanRestart) updater.ApplyOnExit();
    }

    void Set(UpdateState value, string? failure = null)
    {
        State = value;
        Status = value switch
        {
            UpdateState.Idle => Kind == UpdaterKind.Installed
                ? "Not checked yet."
                : "This copy can’t update itself; NetKitty says when a newer version is out.",
            UpdateState.Checking => "Checking for updates…",
            UpdateState.UpToDate => $"NetKitty is up to date. Checked at {LastChecked:HH:mm}.",
            UpdateState.Downloading => $"Downloading NetKitty {AvailableVersion}… {Progress}%",
            UpdateState.Ready => $"NetKitty {AvailableVersion} is ready. It installs when you restart NetKitty.",
            UpdateState.Available => $"NetKitty {AvailableVersion} is out. Download it from netkitty.dev/download/windows.",
            UpdateState.Failed => failure ?? "Couldn’t check for updates.",
            _ => "Updates come with the installed app (NetKitty-Setup.exe).",
        };
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanCheck));
        OnPropertyChanged(nameof(CanRestart));
    }
}
