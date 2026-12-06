using NetKitty.Logic.Sftp;

namespace NetKitty.Logic.App;

/// The SFTP tab's part of the app's state. Owner: sftp.
public sealed partial class AppModel
{
    SftpTabModel? sftp;

    /// The pinned SFTP tab's model, made on first use, which should be on the UI thread:
    /// progress and prompts come back to the thread that made it. Nothing is read from disk
    /// or network until its view starts it.
    public SftpTabModel Sftp => sftp ??= new SftpTabModel(Vault.Hosts, tab =>
        SftpConnector ?? (Core is { } core ? new CoreSftpConnector(core, tab.Prompts, tab.Prompts) : null));

    /// Replaces how the SFTP tab opens a host, as when the terminal's connection pool
    /// shares one connection per host. Null connects through the core directly.
    public ISftpConnector? SftpConnector { get; set; }
}
