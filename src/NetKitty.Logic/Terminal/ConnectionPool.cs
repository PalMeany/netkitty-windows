using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

/// Hands out shared connections and opens terminal tabs, as `ConnectionPool` on the Mac.
/// Use it from the UI thread.
public sealed partial class ConnectionPool : ObservableObject
{
    NetKittyCore? core;
    ISshConnector? connector;
    TerminalSettings? settings;

    /// Set by AppModel when the core opens.
    public NetKittyCore? Core
    {
        get => core;
        set
        {
            core = value;
            connector = value is null ? null : new CoreSshConnector(value);
        }
    }

    /// How connections dial. The core's, unless a test sets another.
    public ISshConnector? Connector { get => connector; set => connector = value; }

    /// What sessions read from the vault.
    public SessionVault Vault { get; set; }

    /// The terminal settings every pane follows. The app's own, from the data folder,
    /// unless set.
    public TerminalSettings Settings
    {
        get => settings ??= TerminalEnvironment.Shared.Settings;
        set => settings = value;
    }

    /// Where connections record themselves for the Logs section.
    public IConnectionAttempts? History { get; set; }

    /// Open connections by host ID.
    public Dictionary<string, ManagedConnection> Connections { get; } = [];

    /// Quick connects: an ID that stands in for a host, with what to connect to. Never saved;
    /// they last as long as the app runs.
    readonly Dictionary<string, (DirectConnection Details, string Label, string? Command)> directs = [];
    readonly Dictionary<string, QuickStream> quickStreams = [];

    public const string DirectPrefix = "quick:";

    /// The panes open anywhere, for snippets run on several hosts and for broadcast.
    public List<TerminalSessionModel> Panes { get; } = [];

    public ConnectionPool() => Vault = new SessionVault(() => core);

    /// A pane is about to connect, the first time or again: the hub starts its session log.
    public event Action<TerminalSessionModel>? PaneStarting;

    internal void NotifyStarting(TerminalSessionModel pane) => PaneStarting?.Invoke(pane);

    /// A terminal tab for this host. The connection starts when its view attaches, or
    /// with `TerminalTabModel.Start`.
    public TerminalTabModel Open(HostRecord host) => new(this, NewPane(host.Id ?? "", host.Label));

    /// A tab for a host ID: a saved host, a serial host or a quick connect.
    public TerminalTabModel Open(string hostId, string label) => new(this, NewPane(hostId, label));

    public TerminalSessionModel NewPane(string hostId, string label)
    {
        var pane = new TerminalSessionModel(hostId, label, this);
        if (Vault.Host(hostId) is { } host)
        {
            pane.StartupInput = StartupInput(host);
        }
        return pane;
    }

    /// What a new shell on this host types first: its startup snippet, run. A snippet that
    /// has gone, or holds only spaces, types nothing.
    public byte[]? StartupInput(HostRecord host)
    {
        if (host.StartupSnippetId is not { } id) return null;
        var script = Vault.Snippets().FirstOrDefault(s => s.Id == id)?.Script;
        if (string.IsNullOrWhiteSpace(script)) return null;
        return SnippetText.Bytes(script, run: true);
    }

    // ---- Quick connects ----

    /// Makes an ID for a connection to a host that is not in the vault. `command` is what the
    /// Logs keep to connect again with, when it says more than `user@host:port`.
    public string RegisterDirect(DirectConnection details, string label, string? command = null)
    {
        var id = DirectPrefix + Guid.NewGuid();
        directs[id] = (details, label, command);
        return id;
    }

    /// Makes an ID for a Telnet quick connect.
    public string RegisterTelnet(TelnetConnection details, string label, string command)
    {
        var id = DirectPrefix + Guid.NewGuid();
        quickStreams[id] = new QuickStream.Telnet(details, label, command);
        return id;
    }

    /// Makes an ID for a serial port opened without saving it.
    public string RegisterSerial(SerialSettings serial, string label)
    {
        var id = DirectPrefix + Guid.NewGuid();
        quickStreams[id] = new QuickStream.Serial(serial, label);
        return id;
    }

    /// The label of a quick connect, or null for any other ID.
    public string? DirectLabel(string hostId) =>
        directs.TryGetValue(hostId, out var d) ? d.Label : quickStreams.TryGetValue(hostId, out var q) ? q.Label : null;

    // ---- Connections ----

    public ManagedConnection? Acquire(string hostId, Guid holder)
    {
        if (connector is null) return null;
        if (!Connections.TryGetValue(hostId, out var connection))
        {
            connection = new ManagedConnection(hostId, connector);
        }
        if (directs.TryGetValue(hostId, out var direct))
        {
            connection.Direct = direct.Details;
            connection.Target = direct.Details.Host + (direct.Details.Port == 22 ? "" : $":{direct.Details.Port}");
            connection.HistoryTarget = new ConnectionAttemptTarget("", direct.Label, connection.Target,
                direct.Details.Username, direct.Command ?? QuickConnectLabel(direct.Details));
            connection.DestinationName = direct.Label;
            var details = direct.Details;
            connection.ResolveRoute = () => Vault.Route(details.JumpHostIds, null, details.Proxy);
        }
        else
        {
            var host = Vault.Host(hostId);
            connection.Target = host is null ? null : Target(host);
            connection.HistoryTarget = host is null ? null : new ConnectionAttemptTarget(
                host.Id ?? "", host.Label, Target(host), Vault.ResolvedIdentity(host)?.Username,
                ProtocolName: host.Protocol().IsMosh ? "mosh" : null);
            if (host is not null) connection.DestinationName = host.Label;
            connection.ResolveRoute = () => Vault.Host(hostId) is { } h ? Vault.Route(h.JumpHostIds, hostId, h.Proxy) : ConnectionRoute.Direct;
        }
        connection.History = History;
        Connections[hostId] = connection;
        connection.Retain(holder);
        return connection;
    }

    public void Release(string hostId, Guid holder)
    {
        if (Connections.TryGetValue(hostId, out var connection) && connection.Release(holder))
            Connections.Remove(hostId);
    }

    /// What the log calls the host.
    public static string Target(HostRecord host) => host.Address + (host.Port == 22 ? "" : $":{host.Port}");

    static string QuickConnectLabel(DirectConnection d) =>
        $"{d.Username}@{d.Host}" + (d.Port == 22 ? "" : $":{d.Port}");

    // ---- Routes ----

    /// What a pane runs, worked out from its host ID each time it starts, so that a host
    /// switched to another protocol uses it from the next connect on.
    public SessionRoute Route(string hostId)
    {
        if (hostId == LocalShellChannel.HostId) return LocalRoute();
        if (quickStreams.TryGetValue(hostId, out var quick)) return QuickRoute(quick);
        if (hostId.StartsWith(DirectPrefix, StringComparison.Ordinal)) return new SessionRoute.Ssh();
        if (Vault.SerialHost(hostId) is { } serial) return SerialRoute(serial);
        if (Vault.Host(hostId) is not { } host) return new SessionRoute.Ssh();
        var protocol = host.Protocol();
        if (protocol.IsSsh) return new SessionRoute.Ssh();
        if (protocol.IsMosh) return new SessionRoute.Unavailable(MoshOnWindows.Unavailable);
        if (protocol.IsTelnet) return TelnetRoute(host);
        return new SessionRoute.Unavailable(
            $"This host connects with {protocol.Other}, which this version of NetKitty does not know. Update NetKitty to connect.");
    }

    /// How the app starts a local shell: set by the app on Windows. Null elsewhere and in
    /// tests, so that nothing offers a local terminal there.
    public static StreamOpener? DefaultLocalShell { get; set; }

    /// The real pseudo console, for the app to set as `DefaultLocalShell`.
    public static readonly StreamOpener PseudoConsole =
        (cols, rows, _, d, _) => Task.FromResult(LocalShellChannel.Start(cols, rows, d));

    /// Starts a local shell, or null when there is none.
    public StreamOpener? LocalShell { get; set; } = DefaultLocalShell;

    /// A shell on this PC. It is not a connection, so the Logs do not list it.
    SessionRoute LocalRoute() => LocalShell is { } open
        ? new SessionRoute.Stream(new StreamTarget(StreamKind.Local, LocalShellChannel.Label, null, open))
        : new SessionRoute.Unavailable("A local terminal needs Windows.");

    SessionRoute TelnetRoute(HostRecord host)
    {
        if (core is not { } c) return new SessionRoute.Unavailable("The vault is not available.");
        var hostId = host.Id ?? "";
        var target = $"{host.Address}:{host.EffectiveTelnetPort()}";
        return new SessionRoute.Stream(new StreamTarget(StreamKind.Telnet, target,
            new ConnectionAttemptTarget(hostId, host.Label, target, null, ProtocolName: "telnet"),
            async (cols, rows, term, d, cancel) => new CoreTerminalChannel(await c.OpenTelnet(hostId, cols, rows, term, d, cancel))));
    }

    SessionRoute SerialRoute(SerialHostRecord serial)
    {
        if (core is not { } c) return new SessionRoute.Unavailable("The vault is not available.");
        var serialId = serial.Id ?? "";
        var target = $"{serial.Path} at {serial.BaudRate}";
        return new SessionRoute.Stream(new StreamTarget(StreamKind.Serial, target,
            new ConnectionAttemptTarget(serialId, serial.Label, target, null, ProtocolName: "serial"),
            async (_, _, _, d, _) => new CoreTerminalChannel(await c.OpenSerialHost(serialId, d))));
    }

    SessionRoute QuickRoute(QuickStream quick)
    {
        if (core is not { } c) return new SessionRoute.Unavailable("The vault is not available.");
        switch (quick)
        {
            case QuickStream.Telnet telnet:
            {
                var target = $"{telnet.Details.Host}:{telnet.Details.Port}";
                return new SessionRoute.Stream(new StreamTarget(StreamKind.Telnet, target,
                    new ConnectionAttemptTarget("", telnet.Label, target, null, telnet.Command, "telnet"),
                    async (cols, rows, term, d, cancel) =>
                        new CoreTerminalChannel(await c.OpenTelnetDirect(telnet.Details, cols, rows, term, d, cancel))));
            }
            case QuickStream.Serial serial:
            {
                var target = $"{serial.Settings.Path} at {serial.Settings.BaudRate}";
                return new SessionRoute.Stream(new StreamTarget(StreamKind.Serial, target,
                    new ConnectionAttemptTarget("", serial.Label, target, null, ProtocolName: "serial"),
                    async (_, _, _, d, _) => new CoreTerminalChannel(await NetkittyFfiMethods.OpenSerialPort(serial.Settings, d))));
            }
            default:
                return new SessionRoute.Unavailable("Unknown connection.");
        }
    }
}

public enum StreamKind { Telnet, Serial, Local }

/// Opens a terminal that is not a shell on an SSH connection: Telnet, a serial port, or a
/// shell on this PC.
public delegate Task<ITerminalChannel> StreamOpener(uint cols, uint rows, string term, TerminalDelegate @delegate, CancelHandle cancel);

/// A Telnet, serial or local terminal, as a pane opens it. `History` is null for what the
/// Logs do not list.
public sealed record StreamTarget(StreamKind Kind, string LogTarget, ConnectionAttemptTarget? History, StreamOpener Open);

/// What a pane runs.
public abstract record SessionRoute
{
    /// A shell on the shared SSH connection.
    public sealed record Ssh : SessionRoute;
    public sealed record Stream(StreamTarget Target) : SessionRoute;
    /// Nothing can open it, and this says why.
    public sealed record Unavailable(string Message) : SessionRoute;
}

/// A quick connect that does not go over SSH.
public abstract record QuickStream(string Label)
{
    public sealed record Telnet(TelnetConnection Details, string Label, string Command) : QuickStream(Label);
    public sealed record Serial(SerialSettings Settings, string Label) : QuickStream(Label);
}

/// The terminal's app-wide state when nobody passes its own: the preference file and the
/// settings in the data folder. The app uses this; tests pass theirs.
public sealed class TerminalEnvironment
{
    public string DataDirectory { get; }
    public IPreferenceStore Preferences { get; }
    public TerminalSettings Settings { get; }

    public TerminalEnvironment(string dataDirectory, IPreferenceStore preferences)
    {
        DataDirectory = dataDirectory;
        Preferences = preferences;
        Settings = new TerminalSettings(preferences);
    }

    static TerminalEnvironment? shared;

    /// From `NETKITTY_DATA_DIR`, or %LOCALAPPDATA%\NetKitty, unless the app set it.
    public static TerminalEnvironment Shared
    {
        get
        {
            if (shared is not null) return shared;
            var dir = App.AppEnvironment.DefaultDataDirectory();
            return shared = new TerminalEnvironment(dir, JsonPreferenceStore.InDataDirectory(dir));
        }
        set => shared = value;
    }
}
