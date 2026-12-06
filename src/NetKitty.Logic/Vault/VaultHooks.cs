using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Vault;

/// What the Vaults tab asks of other areas, without depending on their code. Each area (or the
/// integrator) sets the hooks it implements at startup; while one is null, the Vaults tab hides
/// or disables what needs it, or falls back as each says.
public static class VaultHooks
{
    /// Connects to what the omnibox parsed, without saving it (Terminal). Returns an error to
    /// show, or null. While unset, the omnibox opens a new host with the address filled in,
    /// which connects once the inspector has saved it.
    public static Func<QuickConnectTarget, string?>? QuickConnect { get; set; }

    /// Opens a host in an SFTP tab (SFTP). While unset, Open in SFTP is hidden.
    public static Action<HostRecord>? OpenSftp { get; set; }

    /// Opens a local terminal on this PC (Terminal). While unset, the Terminal button is hidden.
    public static Action? OpenLocalTerminal { get; set; }

    /// Opens a saved serial connection (Terminal). While unset, serial cards can be edited but
    /// not opened.
    public static Action<SerialHostRecord>? OpenSerial { get; set; }

    /// Opens a serial port without saving it (Terminal). While unset, the Serial dialog only saves.
    public static Action<SerialSettings>? OpenSerialPort { get; set; }

    /// Runs a snippet on hosts, each in a tab of its own (Terminal). While unset, Run opens a
    /// terminal tab per host and the script is not typed.
    public static Action<string, IReadOnlyList<HostRecord>>? RunSnippet { get; set; }

    /// Shares a host with a team (Teams). While unset, Share is hidden.
    public static Action<HostRecord>? ShareHost { get; set; }

    /// Terminal themes a host can pick (Terminal): id and name. While unset, the picker is hidden
    /// and a host keeps the theme it has.
    public static Func<IReadOnlyList<(string Id, string Name)>>? TerminalThemes { get; set; }

    /// How a port forward's connection asks about a new host key and for passwords (Terminal).
    /// While unset, a forward to an unknown host or one that asks fails with a message that says
    /// to connect in a terminal first.
    public static Func<HostKeyVerifier>? ForwardHostKeyVerifier { get; set; }
    public static Func<AuthPrompter>? ForwardAuthPrompter { get; set; }
}
