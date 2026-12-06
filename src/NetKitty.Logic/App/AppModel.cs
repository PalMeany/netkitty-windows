using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Shell;
using NetKitty.Logic.Sftp;
using NetKitty.Logic.Terminal;
using NetKitty.Logic.Vault;

namespace NetKitty.Logic.App;

public enum AppPhase { Launching, Unavailable, Welcome, Locked, Unlocked }

/// The app's root state, as `AppModel` on the Mac. Owner: shell.
///
/// Other areas add their models as properties in their own `AppModel.<Area>.cs` partial
/// file, and wire them up in their own `Init<Area>()` partial method, which the constructor
/// calls. The lifecycle events below (`Adopted`, `Unlocked`, `Locking`, `VaultRemoved`,
/// `Synced`, `SignedOut`) are where they react to the app, never by editing this file.
public sealed partial class AppModel : ObservableObject, IDisposable
{
    public AppEnvironment Environment { get; }
    public IPreferenceStore Preferences => Environment.Preferences;
    public VaultModel Vault { get; } = new();
    public ConnectionPool Pool { get; } = new();
    public SessionTabs Tabs { get; }
    /// Shortcuts and palette commands. See `ShellCommands`.
    public ShellCommands Commands { get; } = new();
    public SyncCenter Sync { get; }
    public AppearanceSetting Appearance { get; }
    public AutoLock AutoLock { get; }
    /// Hosts connected to in this run, newest first, for Recent connections. Memory only.
    public RecentHosts Recent { get; } = new();

    [ObservableProperty] private AppPhase phase = AppPhase.Launching;
    [ObservableProperty] private string? unavailableReason;
    /// Why unlocking failed, shown on the lock screen.
    [ObservableProperty] private string? unlockError;
    [ObservableProperty] private CoreStatus? status;
    /// True while the vault's key is missing from Credential Manager.
    [ObservableProperty] private bool keyIsMissing;
    [ObservableProperty] private bool unlockInProgress;
    /// A sign-in or credential flow on screen. It lives here rather than in a view, because
    /// a pending object exists only in memory and an auto-lock must not throw it away.
    [ObservableProperty] private CredentialFlow? credentialFlow;

    public NetKittyCore? Core { get; private set; }

    /// The core was taken over (`Start` or a test's `Adopt`). Status is not read yet.
    public event Action<NetKittyCore>? Adopted;
    /// The vault opened: after unlock, a new local vault, sign-in or recovery.
    public event Action? Unlocked;
    /// The vault is about to lock: drop anything decrypted that is held outside the core.
    public event Action? Locking;
    /// This device's vault, keys and session are gone: close every session.
    public event Action? VaultRemoved;
    /// A sync brought changes in: reload what is on screen.
    public event Action? Synced;
    /// The account left this device (sign out, deleted, detached). Shared sessions end.
    public event Action<string>? SignedOut;

    SyncBridge? syncBridge;
    readonly Action<Action> post;
    DateTimeOffset? lastStaleKeySync;

    public AppModel(AppEnvironment environment)
    {
        Environment = environment;
        // Core callbacks come on core threads; the UI thread is the one that builds the app.
        var context = SynchronizationContext.Current;
        post = context is null ? action => action() : action => context.Post(_ => action(), null);
        Tabs = new SessionTabs(new SftpTabModel());
        Sync = new SyncCenter(Preferences);
        Appearance = new AppearanceSetting(Preferences);
        AutoLock = new AutoLock(Preferences)
        {
            OnLock = Lock,
            HoldsIdleLock = () => CredentialFlow?.WouldLoseWorkOnLock == true,
        };
        Sync.OnStaleKey = StaleKeySync;
        Commands.Performed += _ => AutoLock.MarkActive();
        InitShell();
        InitVault();
        InitTerminal();
        InitSftp();
        InitPlatform();
    }

    partial void InitShell();
    partial void InitVault();
    partial void InitTerminal();
    partial void InitSftp();
    partial void InitPlatform();

    /// Runs on the UI thread: for core callbacks.
    public void Post(Action action) => post(action);

    /// Opens the database. Touches no secret, so a locked vault stays locked.
    public void Start()
    {
        try
        {
            Environment.PrepareDataDirectory();
            Adopt(new NetKittyCore(Environment.DatabasePath, Environment.DeviceName,
                ClientPlatform.Windows, Environment.SecretStore, null,
                Preferences.GetBool(PreferenceKeys.AllowInsecureServer)));
        }
        catch (Exception error)
        {
            UnavailableReason = error.DisplayMessage();
            Phase = AppPhase.Unavailable;
        }
    }

    /// Takes over an existing core. Tests come in here.
    public void Adopt(NetKittyCore core)
    {
        Core = core;
        Vault.Core = core;
        Pool.Core = core;
        syncBridge = new SyncBridge(Sync, ReloadAfterSync, post);
        Adopted?.Invoke(core);
        Refresh();
    }

    /// Reads the core's status and moves to the phase it implies.
    public void Refresh()
    {
        if (Core is null) return;
        try
        {
            var status = Core.Status();
            Status = status;
            // Unlocked comes first: right after signing in on a new device there is no vault
            // yet, until the first sync brings or creates it. Locked before that, the account
            // is still here, so unlocking is the way on and not signing in again.
            Phase = status.Unlocked ? AppPhase.Unlocked
                : status.HasVault || status.SignedIn ? AppPhase.Locked
                : AppPhase.Welcome;
        }
        catch (Exception error)
        {
            UnavailableReason = error.DisplayMessage();
            Phase = AppPhase.Unavailable;
        }
    }

    partial void OnPhaseChanged(AppPhase value)
    {
        OnPropertyChanged(nameof(IsLocked));
        OnPropertyChanged(nameof(AwaitingFirstVault));
    }

    partial void OnStatusChanged(CoreStatus? value)
    {
        OnPropertyChanged(nameof(AwaitingFirstVault));
        OnPropertyChanged(nameof(IsSignedIn));
    }

    public bool IsLocked => Phase != AppPhase.Unlocked;
    public bool IsSignedIn => Status?.SignedIn == true;

    /// Signed in on a new device, before the first sync. Items go into a vault, so nothing
    /// can be saved yet, and a sync that doesn't finish leaves this state in place.
    public bool AwaitingFirstVault => Phase == AppPhase.Unlocked && Status?.HasVault == false;

    // Vault

    public async Task CreateLocalVault()
    {
        if (Core is null) return;
        await Core.CreateLocalVault();
        await DidUnlock();
    }

    public async Task Unlock()
    {
        if (Core is null || UnlockInProgress) return;
        UnlockInProgress = true;
        UnlockError = null;
        KeyIsMissing = false;
        try
        {
            await Core.Unlock();
            await DidUnlock();
        }
        catch (CoreException.NotInitialized)
        {
            KeyIsMissing = true;
            UnlockError = "The key for this vault is not in Credential Manager on this PC.";
        }
        catch (Exception error)
        {
            UnlockError = error.DisplayMessage();
        }
        finally
        {
            UnlockInProgress = false;
        }
    }

    /// Everything that follows a successful unlock. Sync is not automatic in the core.
    public async Task DidUnlock()
    {
        Refresh();
        // This can fail on a new device, which has no vault until the sync below.
        try { Vault.Reload(); } catch { }
        AutoLock.MarkActive();
        Unlocked?.Invoke();
        await SyncAfterAuthentication();
        Refresh();
    }

    /// Syncs once and goes live, if this device has an account.
    public async Task SyncAfterAuthentication()
    {
        if (Status?.SignedIn != true)
        {
            Sync.Reset();
            await TeamsDidUnlock();
            return;
        }
        await SyncNow();
        StartLive();
        await TeamsDidUnlock();
    }

    /// A team key rotated under a sync. Team sync takes the new key, and then items sync
    /// again; at most once a minute, so a server that keeps saying it can't spin this.
    void StaleKeySync()
    {
        var now = DateTimeOffset.Now;
        if (lastStaleKeySync is { } last && now - last < TimeSpan.FromMinutes(1)) return;
        lastStaleKeySync = now;
        _ = StaleKeySyncAsync();
    }

    async Task StaleKeySyncAsync()
    {
        await TeamsSync();
        await SyncNow();
    }

    public async Task SyncNow()
    {
        if (Core is null) return;
        Sync.Begin();
        try
        {
            var summary = await Core.SyncNow();
            Sync.Record(summary);
            ReloadAfterSync();
        }
        catch (Exception error)
        {
            if (error.IsRateLimited()) Sync.Postpone();
            else Sync.Fail(SyncFailure.Code(error), error.DisplayMessage());
        }
    }

    /// An edit on this device. Live sync sends it, so all that changes here is the count.
    public void LocalChangeMade()
    {
        try { if (Core?.Status() is { } status) Status = status; } catch { }
    }

    void StartLive()
    {
        if (Core is null || syncBridge is null) return;
        try { Core.StartLive(syncBridge); } catch { /* polling picks it up on the next sync */ }
    }

    void ReloadAfterSync()
    {
        try { Vault.Reload(); } catch { }
        try { if (Core?.Status() is { } status) Status = status; } catch { }
        Synced?.Invoke();
    }

    /// Drops decrypted data from memory. Open sessions stay connected, behind a cover.
    public void Lock()
    {
        if (Core is null || Phase != AppPhase.Unlocked) return;
        Locking?.Invoke();
        Core.Lock();
        // The core has just emptied any pending change, so its flow has to move on.
        CredentialFlow?.VaultLocked();
        TeamsReset("NetKitty was locked.");
        Sync.Reset();
        Refresh();
    }

    // Account

    /// Opens a flow, unless the one on screen holds a change. Its pending object may be all
    /// that can still settle it, and replacing the flow would drop that with nobody deciding.
    public bool Present(CredentialFlow flow)
    {
        if (CredentialFlow?.HoldsPendingChange == true) return false;
        CredentialFlow = flow;
        return true;
    }

    /// Closes the flow on screen, if it is this one (or any, given null).
    public void Dismiss(CredentialFlow? flow = null)
    {
        if (flow is null || CredentialFlow == flow) CredentialFlow = null;
    }

    public async Task SignIn(string email, string password, string? secretKey)
    {
        if (Core is null) return;
        await Core.Login(AccountEmail.Cleaned(email), password, secretKey);
        await DidUnlock();
    }

    public async Task SignOut()
    {
        if (Core is null) return;
        try
        {
            await Core.Logout();
        }
        finally
        {
            Refresh();
            Sync.Reset();
            TeamsReset("You signed out.");
            SignedOut?.Invoke("You signed out.");
        }
    }

    /// Erases this device's vault, keys and session. Unsynced changes are gone for good.
    public async Task RemoveVaultFromDevice()
    {
        if (Core is null) return;
        await Core.RemoveVaultFromDevice();
        TeamsReset("The vault was removed from this PC.");
        Tabs.CloseAll();
        Recent.Forget();
        VaultRemoved?.Invoke();
        try { Vault.Reload(); } catch { }
        Sync.Reset();
        KeyIsMissing = false;
        UnlockError = null;
        Refresh();
    }

    public async Task DeleteAccount(string password)
    {
        if (Core is null) return;
        await Core.DeleteAccount(password);
        TeamsReset("The account was deleted.");
        SignedOut?.Invoke("The account was deleted.");
        Sync.Reset();
        Refresh();
    }

    /// Leaves the account behind and keeps every item. Registering works after this, with
    /// any address. Signing in to an existing account does not: vaults don't merge.
    public async Task DetachFromServer()
    {
        if (Core is null) return;
        await Core.DetachFromServer();
        TeamsReset("This PC left the account.");
        SignedOut?.Invoke("This PC left the account.");
        Sync.Reset();
        try { Vault.Reload(); } catch { }
        Refresh();
    }

    /// Only for the user's own answer to `KdfChanged`: never call this on anything a server
    /// said.
    public void AcceptKdfChange() => Core?.AcceptKdfChange();

    /// Only for the user's own choice, on a device still holding a key the account dropped.
    public void ClearSecretKey()
    {
        Core?.ClearSecretKey();
        Refresh();
    }

    public async Task<ServerInfo> SetServer(string url, bool allowInsecure)
    {
        if (Core is null) throw new CoreException.NotInitialized();
        var info = await Core.SetServerUrl(url, allowInsecure);
        Preferences.Set(PreferenceKeys.AllowInsecureServer, allowInsecure);
        Refresh();
        return info;
    }

    /// Closes the core and its database: on quit, and in tests before the folder goes
    /// (Windows can't delete a file that is still open).
    public void Dispose()
    {
        var core = Core;
        Core = null;
        if (core is null) return;
        try { core.StopLive(); } catch { }
        core.Dispose();
    }

    /// The server this device uses, or the default one before any.
    public string ServerUrl => Status?.ServerUrl is { Length: > 0 } url ? url : NetkittyFfiMethods.DefaultServerUrl();
    public bool AllowInsecureServer => Preferences.GetBool(PreferenceKeys.AllowInsecureServer);
}
