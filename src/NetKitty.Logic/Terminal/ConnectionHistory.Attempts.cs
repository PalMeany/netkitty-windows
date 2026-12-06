using NetKitty.Logic.Vault;

namespace NetKitty.Logic.Terminal;

/// The Logs section's history (`AppModel.History`, the vault area's) as the pool reports to it.
public sealed class ConnectionHistoryAttempts(ConnectionHistory history) : IConnectionAttempts
{
    public ConnectionHistory History => history;

    public object? Begin(ConnectionAttemptTarget t) =>
        history.Begin(new ConnectionHistory.Target(t.HostId, t.HostLabel, t.Address, t.Username, t.QuickConnect, t.ProtocolName));

    public void Connected(object entry) => history.Connected((Guid)entry);
    public void Opened(object entry, AttemptChannel channel) =>
        history.Opened((Guid)entry, channel == AttemptChannel.Sftp ? ConnectionChannel.Sftp : ConnectionChannel.Shell);
    public void Warned(object entry, string message) => history.Warned((Guid)entry, message);
    public void Failed(object entry, string reason) => history.Failed((Guid)entry, reason);
    public void Cancelled(object entry) => history.Cancelled((Guid)entry);
    public void Ended(object entry, bool dropped) => history.Ended((Guid)entry, dropped);
}
