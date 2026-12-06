using NetKitty.Logic.Teams;

namespace NetKitty.Logic.App;

/// Teams and the vault switcher, and the hooks the app's lifecycle calls.
public sealed partial class AppModel
{
    /// Teams, team sync and shared hosts. Empty for a local vault.
    public TeamsModel Teams { get; } = new();
    /// The vaults by the Vaults tab: personal and every team vault.
    public VaultSwitcherModel VaultSwitcher => vaultSwitcher ??= new VaultSwitcherModel(this);
    VaultSwitcherModel? vaultSwitcher;

    partial void InitShell()
    {
        Teams.IsSignedIn = () => Status?.SignedIn == true;
        Teams.OnVaultsChanged = () =>
        {
            ReloadAfterSync();
            VaultSwitcher.Reload();
        };
        Adopted += core => Teams.Backend = new CoreTeamsBackend(core);
        Unlocked += () => VaultSwitcher.Reload();
        // Remote SFTP panes hold decrypted credentials' sessions: they end with the lock.
        Locking += () => sftp?.CloseRemotes();
    }

    Task TeamsDidUnlock() => Teams.DidUnlock();
    Task TeamsSync() => Teams.Sync();

    /// Shared sessions end with this too: the terminal area listens to `Locking` and
    /// `SignedOut`. `reason` is what they say.
    void TeamsReset(string reason)
    {
        Teams.Reset();
        VaultSwitcher.Reload();
    }
}
