using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Shell;
using NetKitty.Logic.Terminal;
using NetKitty.Logic.Vault;

namespace NetKitty.Logic.App;

public enum AppPhase { Launching, Unavailable, Welcome, Locked, Unlocked }

/// The app's root state, as `AppModel` on the Mac. Owner: shell. Other areas add their
/// models as properties in their own `AppModel.<Area>.cs` partial file.
public sealed partial class AppModel : ObservableObject
{
    public AppEnvironment Environment { get; }
    public VaultModel Vault { get; } = new();
    public ConnectionPool Pool { get; } = new();
    public SessionTabs Tabs { get; } = new();

    [ObservableProperty] private AppPhase phase = AppPhase.Launching;
    [ObservableProperty] private string? unavailableReason;
    [ObservableProperty] private string? unlockError;
    [ObservableProperty] private CoreStatus? status;

    public NetKittyCore? Core { get; private set; }

    public AppModel(AppEnvironment environment) => Environment = environment;

    /// Opens the database. Touches no secret, so a locked vault stays locked.
    public void Start()
    {
        try
        {
            Environment.PrepareDataDirectory();
            Adopt(new NetKittyCore(Environment.DatabasePath, Environment.DeviceName,
                ClientPlatform.Windows, Environment.SecretStore, null, false));
        }
        catch (Exception error)
        {
            UnavailableReason = error.Message;
            Phase = AppPhase.Unavailable;
        }
    }

    /// Takes over an existing core. Tests come in here.
    public void Adopt(NetKittyCore core)
    {
        Core = core;
        Vault.Core = core;
        Pool.Core = core;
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
            Phase = status.Unlocked ? AppPhase.Unlocked
                : status.HasVault || status.SignedIn ? AppPhase.Locked
                : AppPhase.Welcome;
        }
        catch (Exception error)
        {
            UnavailableReason = error.Message;
            Phase = AppPhase.Unavailable;
        }
    }

    public async Task CreateLocalVault()
    {
        if (Core is null) return;
        await Core.CreateLocalVault();
        DidUnlock();
    }

    public async Task Unlock()
    {
        if (Core is null) return;
        UnlockError = null;
        try
        {
            await Core.Unlock();
            DidUnlock();
        }
        catch (Exception error)
        {
            UnlockError = error.Message;
        }
    }

    void DidUnlock()
    {
        Refresh();
        try { Vault.Reload(); } catch { /* a new device has no vault until the first sync */ }
    }
}
