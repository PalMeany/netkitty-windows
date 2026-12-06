using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

/// Opens and keeps connections, as `ConnectionPool` on the Mac. Owner: terminal.
/// STUB from the scaffold: the terminal agent replaces it and keeps `Core` and `Open`.
public sealed partial class ConnectionPool
{
    public NetKittyCore? Core { get; set; }

    /// A terminal tab for this host. The connection starts when the view attaches.
    public TerminalTabModel Open(HostRecord host) => new(host);
}
