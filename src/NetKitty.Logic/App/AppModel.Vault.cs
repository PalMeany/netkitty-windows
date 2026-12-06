using NetKitty.Core.Ffi;
using NetKitty.Logic.Cloud;
using NetKitty.Logic.Forwards;
using NetKitty.Logic.Shell;
using NetKitty.Logic.Vault;

namespace NetKitty.Logic.App;

/// The vault area's part of the app model. Owner: vault.
public sealed partial class AppModel
{
    VaultPreferences? vaultPreferences;
    ConnectionHistory? history;
    ForwardsModel? forwards;
    CloudAccountStore? cloudAccounts;

    /// Touch and PIN prompts for FIDO2 security keys, registered with every core this model
    /// adopts when the core supports them. A view shows `Current` and answers.
    public SecurityKeyPrompts SecurityKeys { get; } = new();

    /// Grid or List, the sort of each section, and the vault in view.
    public VaultPreferences VaultPreferences =>
        vaultPreferences ??= new VaultPreferences(Path.Combine(Environment.DataDirectory, "vault-view.json"));

    /// The Logs section's connection log, kept on this PC only. The terminal and SFTP areas
    /// report connections to it (`Begin`, `Connected`, `Opened`, `Failed`, `Ended`).
    public ConnectionHistory History =>
        history ??= new ConnectionHistory(Path.Combine(Environment.DataDirectory, "connection-history.json"));

    /// Port forwards running on this PC. Create it on the UI thread: it reports there.
    public ForwardsModel Forwards => forwards ??= new ForwardsModel(new CoreForwardConnector(() => Core));

    /// Cloud accounts for Cloud Import: names in the data folder, credentials in the secret store.
    /// They stay on this PC.
    public CloudAccountStore CloudAccounts =>
        cloudAccounts ??= new CloudAccountStore(Path.Combine(Environment.DataDirectory, "cloud-accounts.json"), Environment.SecretStore);

    /// Connect on a host: a terminal tab for it, through the shell's `OpenHost` (the terminal
    /// area's opener, or the connection pool), selected and recorded in Recent. Returns the tab.
    public TabItem? ConnectHost(HostRecord host)
    {
        OpenHost(host);
        return Tabs.Selected;
    }

    /// Asks the Vaults tab to show a section ("hosts", "keychain", "forwards", "snippets",
    /// "knownHosts", "logs"), from the palette or a menu.
    public event Action<string>? VaultSectionRequested;

    /// Asks the Vaults tab to open a host in the inspector, as Edit Host from a tab does.
    public event Action<string>? EditHostRequested;

    public void ShowVaultSection(string section) => VaultSectionRequested?.Invoke(section);
    public void EditHost(string hostId) => EditHostRequested?.Invoke(hostId);

    /// Wires the vault area into the app: the vault switcher by the Vaults tab follows this
    /// model's vault in view, and the palette gets Vaults sections, group paths and quick
    /// connect.
    partial void InitVault()
    {
        Vault.Preferences = VaultPreferences;
        Adopted += core =>
        {
            if (!SecurityKeyPrompts.Supported) return;
            try { core.SetSecurityKeyPrompter(SecurityKeys); }
            catch (CoreException) { }
        };
        VaultSwitcher.Selected = () => Vault.HasTeamVaults ? Vault.SelectedVaultId : null;
        VaultSwitcher.Select = id =>
        {
            try { Vault.SelectVault(id); }
            catch (CoreException) { }
        };
        Palette.ShowVaultSection = ShowVaultSection;
        Palette.GroupPath = host => Vault.GroupPath(host.GroupId) is { Count: > 0 } path ? string.Join(" / ", path.Select(g => g.Name)) : null;
        Palette.QuickConnect = text =>
        {
            if (VaultHooks.QuickConnect is null || QuickConnectTarget.Parse(text) is not { } target) return null;
            return new PaletteEntry("quick:" + target.Label, $"Connect to {target.Label}", () => VaultHooks.QuickConnect?.Invoke(target))
            {
                Subtitle = "Without saving it",
                Glyph = "\uE703",
            };
        };
    }
}
