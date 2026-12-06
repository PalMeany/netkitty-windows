using System.Text;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Vault;

namespace NetKitty.Logic.Import;

/// How a host from another client connects. SSH, Telnet and serial lines come across; the
/// others are shown in the review and left unticked.
public enum ImportProtocol { Ssh, Telnet, Rlogin, Raw, Serial, Rdp, Vnc, Other }

public static class ImportProtocols
{
    public static string Title(this ImportProtocol kind) => kind switch
    {
        ImportProtocol.Ssh => "SSH",
        ImportProtocol.Telnet => "Telnet",
        ImportProtocol.Rlogin => "Rlogin",
        ImportProtocol.Raw => "Raw",
        ImportProtocol.Serial => "Serial",
        ImportProtocol.Rdp => "RDP",
        ImportProtocol.Vnc => "VNC",
        _ => "Other",
    };

    public static ushort DefaultPort(this ImportProtocol kind) => kind switch
    {
        ImportProtocol.Ssh => 22,
        ImportProtocol.Telnet => 23,
        ImportProtocol.Rlogin => 513,
        ImportProtocol.Rdp => 3389,
        ImportProtocol.Vnc => 5900,
        _ => 0,
    };

    /// NetKitty connects to these: SSH, and Telnet as a host of its own protocol.
    public static bool CanConnect(this ImportProtocol kind) => kind is ImportProtocol.Ssh or ImportProtocol.Telnet;
}

/// One host as another client described it, before anything is saved.
public sealed record ImportedHost
{
    public required string Label { get; init; }
    public required string Address { get; init; }
    public ushort Port { get; init; }
    public string? Username { get; init; }
    /// Folder names from the top down. Empty is no group.
    public IReadOnlyList<string> GroupPath { get; init; } = [];
    public ImportProtocol Protocol { get; init; } = ImportProtocol.Ssh;
    public IReadOnlyList<string> Tags { get; init; } = [];
    /// A private key path on the machine the export came from. Only noted: the file is not read.
    public string? KeyFile { get; init; }
    public HostProxyRecord? Proxy { get; init; }
    public bool AgentForwarding { get; init; }
    /// Serial line speed, for serial sessions.
    public uint? BaudRate { get; init; }
    /// Settings that could not come across, in a sentence each.
    public IReadOnlyList<string> Remarks { get; init; } = [];

    /// `user@host:port`, as the review lists it.
    public string Target
    {
        get
        {
            var user = Username is null ? "" : Username + "@";
            var host = Address.Contains(':') ? $"[{Address}]" : Address;
            return Port == 0 ? $"{user}{host}" : $"{user}{host}:{Port}";
        }
    }
}

/// What a parser found: the hosts, and how many entries it had to leave out.
public sealed record HostImportParse(IReadOnlyList<ImportedHost> Hosts, int Skipped = 0);

public sealed class HostImportException(string message) : Exception(message)
{
    public static HostImportException Unreadable() => new("This file could not be read as text.");
    public static HostImportException NothingFound(string source) => new($"No hosts found. Check that this is a {source} export.");
}

/// The clients NetKitty imports from.
public enum HostImportSource { Putty, MobaXterm, SecureCrt, Csv }

public static class HostImportSources
{
    public static string Title(this HostImportSource source) => source switch
    {
        HostImportSource.Putty => "PuTTY",
        HostImportSource.MobaXterm => "MobaXterm",
        HostImportSource.SecureCrt => "SecureCRT",
        _ => "CSV",
    };

    /// The tag every imported host gets, so the import can be found and undone.
    public static string Tag(this HostImportSource source) => source switch
    {
        HostImportSource.Putty => "putty",
        HostImportSource.MobaXterm => "mobaxterm",
        HostImportSource.SecureCrt => "securecrt",
        _ => "csv",
    };

    /// How to get the file, in a sentence or two.
    public static string HowTo(this HostImportSource source) => source switch
    {
        HostImportSource.Putty =>
            "Read the sessions PuTTY saved on this PC, or choose a .reg file exported on another one with:\n"
            + @"reg export HKCU\Software\SimonTatham\PuTTY\Sessions putty.reg",
        HostImportSource.MobaXterm =>
            "In MobaXterm, right-click User sessions and choose Export all sessions to file. That makes a .mxtsessions file.",
        HostImportSource.SecureCrt => "In SecureCRT, choose Tools, Export Settings, pick Sessions and save as XML.",
        _ => "One host per row: label, address, port, username, group, tags. Groups nest with a slash (Production/Web) and tags split with a semicolon.",
    };

    public static string[] FileExtensions(this HostImportSource source) => source switch
    {
        HostImportSource.Putty => [".reg"],
        HostImportSource.MobaXterm => [".mxtsessions", ".ini", ".txt"],
        HostImportSource.SecureCrt => [".xml"],
        _ => [".csv", ".txt"],
    };

    /// Reads an export. Throws `HostImportException` when it holds no host.
    public static HostImportParse Parse(this HostImportSource source, byte[] data)
    {
        HostImportParse result;
        if (source == HostImportSource.SecureCrt)
        {
            result = SecureCrtImport.Parse(data);
        }
        else
        {
            var text = ImportText.Decode(data) ?? throw HostImportException.Unreadable();
            result = source switch
            {
                HostImportSource.Putty => PuttyImport.Parse(text),
                HostImportSource.MobaXterm => MobaXtermImport.Parse(text),
                _ => CsvHostImport.Parse(text),
            };
        }
        if (result.Hosts.Count == 0) throw HostImportException.NothingFound(source.Title());
        return result;
    }
}

/// Text from Windows tools: `reg export` writes UTF-16 with a byte order mark, and older tools
/// write the ANSI code page.
public static class ImportText
{
    static ImportText() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static string? Decode(byte[] data)
    {
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE) return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF) return Strict(data, 3);
        // UTF-16 with no mark: ASCII text has a zero in every other byte.
        if (data.Length >= 4 && data[1] == 0 && data[3] == 0 && data[0] != 0) return Encoding.Unicode.GetString(data);
        return Strict(data, 0) ?? Encoding.GetEncoding(1252).GetString(data);
    }

    static string? Strict(byte[] data, int offset)
    {
        try { return new UTF8Encoding(false, true).GetString(data, offset, data.Length - offset); }
        catch (DecoderFallbackException) { return null; }
    }

    public static string[] Lines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    /// `user@host`, split. A bare host has no user.
    public static (string? User, string Host) SplitUser(string value)
    {
        var at = value.LastIndexOf('@');
        if (at < 0) return (null, value);
        var user = value[..at];
        return (user.Length == 0 ? null : user, value[(at + 1)..]);
    }

    public static string? Trimmed(string? value) => Words.Trimmed(value);
}
