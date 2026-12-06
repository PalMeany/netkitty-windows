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

    /// Connect on a host: a terminal tab for it, opened through the connection pool, and
    /// selected. Returns the tab.
    public TabItem ConnectHost(HostRecord host)
    {
        var terminal = Pool.Open(host);
        return Tabs.Add(new TabItem { Kind = TabKind.Terminal, Content = terminal, Title = host.Label });
    }
}
