using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Vault;

/// New, unsaved records, as `.draft()` on the Mac. Arrays are empty rather than null, since
/// the generated records default some of them to null.
public static class Drafts
{
    public static HostRecord Host(string? groupId = null) => new(
        Id: null, Label: "", Address: "", Port: 22, GroupId: groupId, IdentityId: null, Tags: [],
        Notes: null, KeepaliveSecs: null, JumpHostIds: [], AgentForwarding: false,
        StartupSnippetId: null, ReadOnly: false, ExtraJson: "", Env: [], Charset: null,
        Backspace: null, Proxy: null, Protocol: null, TelnetPort: null, MoshServer: null);

    public static IdentityRecord Identity() => new(
        Id: null, Label: "", Username: "", Password: null, SshKeyId: null, ReadOnly: false, ExtraJson: "");

    public static GroupRecord Group(string? parentId = null) => new(
        Id: null, Name: "", ParentId: parentId, DefaultIdentityId: null, ReadOnly: false, ExtraJson: "");

    public static SnippetRecord Snippet() => new(
        Id: null, Label: "", Script: "", Tags: [], ReadOnly: false, ExtraJson: "", TargetHostIds: []);

    public static PortForwardRecord Forward(string hostId) => new(
        Id: null, Label: "", HostId: hostId, Kind: "local", BindAddress: "127.0.0.1", BindPort: 0,
        DestAddress: null, DestPort: null, ReadOnly: false, ExtraJson: "");

    public static SerialHostRecord Serial(string? groupId = null) => new(
        Id: null, Label: "", Path: "", GroupId: groupId, Tags: []);

    /// The arrays the core may hand back as null, made empty, so that code can rely on them.
    public static HostRecord Normalized(this HostRecord host) =>
        host.Env is null || host.Tags is null || host.JumpHostIds is null
            ? host with { Env = host.Env ?? [], Tags = host.Tags ?? [], JumpHostIds = host.JumpHostIds ?? [] }
            : host;

    public static SnippetRecord Normalized(this SnippetRecord snippet) =>
        snippet.TargetHostIds is null || snippet.Tags is null
            ? snippet with { TargetHostIds = snippet.TargetHostIds ?? [], Tags = snippet.Tags ?? [] }
            : snippet;

    public static SerialHostRecord Normalized(this SerialHostRecord serial) =>
        serial.Tags is null ? serial with { Tags = [] } : serial;
}

/// How the app reaches a saved host. The core stores `ssh` (or nothing), `telnet` or `mosh`;
/// any other value came from a newer version and is kept as it is.
public readonly record struct HostProtocol(string Stored)
{
    public static readonly HostProtocol Ssh = new("ssh");
    public static readonly HostProtocol Telnet = new("telnet");
    public static readonly HostProtocol Mosh = new("mosh");

    /// What the picker offers.
    public static readonly HostProtocol[] Choices = [Ssh, Telnet, Mosh];

    public static HostProtocol From(string? stored) =>
        string.IsNullOrEmpty(stored) || stored == "ssh" ? Ssh : new HostProtocol(stored);

    public bool IsKnown => Stored is "ssh" or "telnet" or "mosh";

    /// What goes into `HostRecord.Protocol`: nothing for SSH, the default.
    public string? ToStored() => Stored == "ssh" ? null : Stored;

    public string Title => Stored switch
    {
        "ssh" => "SSH",
        "telnet" => "Telnet",
        "mosh" => "Mosh",
        _ => $"{Stored} (not known here)",
    };

    /// The card's subtitle and the Logs column: lower case, as Termius writes "ssh".
    public string Short => Stored;

    /// Telnet signs in at the server's own prompt, so the vault's credentials are not used.
    public bool UsesCredentials => Stored != "telnet";

    /// SFTP and port forwards need SSH, which a Mosh host has too.
    public bool HasSsh => Stored is "ssh" or "mosh";
}

public static class HostRecordExtensions
{
    public const ushort DefaultTelnetPort = 23;
    public const string TerminalThemeKey = "netkittyTerminalTheme";
    public const string SessionLogKey = "netkittySessionLog";
    public const string ImportSourceKey = "netkittyImportedFrom";
    public const string CloudAccountKey = "netkittyCloudAccount";
    public const string CloudInstanceKey = "netkittyCloudInstance";

    public static string ItemId(this HostRecord host) => host.Id ?? "";
    public static string ItemId(this GroupRecord group) => group.Id ?? "";
    public static string ItemId(this IdentityRecord identity) => identity.Id ?? "";
    public static string ItemId(this SshKeyRecord key) => key.Id ?? "";
    public static string ItemId(this KnownHostRecord known) => known.Id ?? "";
    public static string ItemId(this PortForwardRecord forward) => forward.Id ?? "";
    public static string ItemId(this SnippetRecord snippet) => snippet.Id ?? "";
    public static string ItemId(this SerialHostRecord serial) => serial.Id ?? "";

    public static HostProtocol Proto(this HostRecord host) => HostProtocol.From(host.Protocol);

    /// The port Telnet dials: its own, or 23.
    public static ushort EffectiveTelnetPort(this HostRecord host) => host.TelnetPort ?? DefaultTelnetPort;

    /// The terminal theme this host always opens with, instead of the one in Settings.
    public static string? TerminalThemeId(this HostRecord host) => ExtraFields.String(TerminalThemeKey, host.ExtraJson);

    public static HostRecord WithTerminalThemeId(this HostRecord host, string? themeId) =>
        host with { ExtraJson = ExtraFields.Setting(TerminalThemeKey, themeId, host.ExtraJson) };

    /// This host's own choice about session logs: on, off, or null to follow Settings.
    public static bool? SessionLogging(this HostRecord host) =>
        ExtraFields.String(SessionLogKey, host.ExtraJson) switch
        {
            "on" => true,
            "off" => false,
            _ => null,
        };

    public static HostRecord WithSessionLogging(this HostRecord host, bool? on) =>
        host with { ExtraJson = ExtraFields.Setting(SessionLogKey, on is null ? null : on.Value ? "on" : "off", host.ExtraJson) };

    /// The cloud account and machine this host was imported from, for refreshing its address.
    public static (string Account, string Instance)? CloudSource(this HostRecord host)
    {
        var account = ExtraFields.String(CloudAccountKey, host.ExtraJson);
        var instance = ExtraFields.String(CloudInstanceKey, host.ExtraJson);
        return account is null || instance is null ? null : (account, instance);
    }

    /// "telnet example.com:2323", "Mosh …", or "SSH example.com:22", for a connection screen.
    public static string ConnectionSummary(this HostRecord host) => host.Proto().Stored switch
    {
        "telnet" => $"Telnet {host.Address}:{host.EffectiveTelnetPort()}",
        "mosh" => $"Mosh {host.Address}, started over SSH on {host.Port}",
        _ => $"SSH {host.Address}:{host.Port}",
    };

    /// `address`, or `address:port` when the port is not 22, as Copy Address puts it.
    public static string AddressText(string address, ushort port) =>
        port == 22 ? address : $"{address}:{port}";

    /// "115200 8N1", as serial settings are usually written.
    public static string LineSummary(this SerialHostRecord serial)
    {
        var parity = serial.Parity switch { "none" => "N", "odd" => "O", "even" => "E", _ => "?" };
        return $"{serial.BaudRate} {serial.DataBits}{parity}{serial.StopBits}";
    }

    public static string Subtitle(this SerialHostRecord serial) => $"serial, {serial.LineSummary()}";
}

/// The system a host runs, for the coloured badge on its card. Guessed from its name and
/// tags until the core reports what the server says after connecting.
public enum HostOS { Ubuntu, Debian, Arch, Centos, Fedora, Alpine, Redhat, Freebsd, Macos, Windows, Generic }

public static class HostOSGuess
{
    static readonly (string Word, HostOS Os)[] Words =
    [
        ("ubuntu", HostOS.Ubuntu), ("debian", HostOS.Debian), ("arch", HostOS.Arch), ("centos", HostOS.Centos),
        ("rocky", HostOS.Centos), ("alma", HostOS.Centos), ("fedora", HostOS.Fedora), ("alpine", HostOS.Alpine),
        ("rhel", HostOS.Redhat), ("redhat", HostOS.Redhat), ("freebsd", HostOS.Freebsd), ("macos", HostOS.Macos),
        ("mac", HostOS.Macos), ("windows", HostOS.Windows), ("win", HostOS.Windows),
    ];

    public static HostOS Guess(string label, IEnumerable<string>? tags = null)
    {
        var text = string.Join(' ', new[] { label }.Concat(tags ?? [])).ToLowerInvariant();
        var tokens = new List<string>();
        var current = new System.Text.StringBuilder();
        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c)) current.Append(c);
            else if (current.Length > 0) { tokens.Add(current.ToString()); current.Clear(); }
        }
        if (current.Length > 0) tokens.Add(current.ToString());
        foreach (var token in tokens)
            foreach (var (word, os) in Words)
                if (token == word || (token.StartsWith(word, StringComparison.Ordinal) && word.Length > 4))
                    return os;
        return HostOS.Generic;
    }

    /// One or two letters drawn on the badge; empty for a glyph instead.
    public static string Glyph(this HostOS os) => os switch
    {
        HostOS.Ubuntu => "U",
        HostOS.Debian => "D",
        HostOS.Arch => "A",
        HostOS.Centos => "C",
        HostOS.Fedora => "F",
        HostOS.Alpine => "Al",
        HostOS.Redhat => "RH",
        HostOS.Freebsd => "BSD",
        HostOS.Windows => "W",
        _ => "",
    };

    /// The design token of the badge colour: `NkOs<Name>Brush`.
    public static string BrushKey(this HostOS os) => $"NkOs{os}Brush";
}
