using System.Runtime.Versioning;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Import;

/// One PuTTY saved session: its name as PuTTY shows it, and its values as text (a DWORD in
/// decimal), as both the registry and a `.reg` export hold them.
public sealed record PuttySession(string Name, IReadOnlyDictionary<string, string> Values);

/// Where PuTTY keeps its sessions on Windows: `HKCU\Software\SimonTatham\PuTTY\Sessions`. Behind
/// an interface so the parsing is tested with fake sessions on any OS.
public interface IPuttySessionStore
{
    /// The sessions saved on this PC, or none when PuTTY has saved none.
    IReadOnlyList<PuttySession> ReadSessions();
}

/// The registry of the user signed in. Only reads, and only PuTTY's Sessions key.
[SupportedOSPlatform("windows")]
public sealed class WindowsPuttyRegistry : IPuttySessionStore
{
    public const string SessionsKey = @"Software\SimonTatham\PuTTY\Sessions";

    public IReadOnlyList<PuttySession> ReadSessions()
    {
        using var root = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(SessionsKey, writable: false);
        if (root is null) return [];
        var sessions = new List<PuttySession>();
        foreach (var encoded in root.GetSubKeyNames())
        {
            using var key = root.OpenSubKey(encoded, writable: false);
            if (key is null) continue;
            var values = new Dictionary<string, string>();
            foreach (var name in key.GetValueNames())
            {
                switch (key.GetValue(name))
                {
                    case string text: values[name] = text; break;
                    case int number: values[name] = ((uint)number).ToString(); break;
                }
            }
            sessions.Add(new PuttySession(PuttyImport.DecodeName(encoded), values));
        }
        return sessions;
    }
}

/// PuTTY's saved sessions, from the registry or from `reg export
/// HKCU\Software\SimonTatham\PuTTY\Sessions`. Each session is a key named after the session,
/// URL-encoded (`My%20Server`), with string values and `dword:` hex numbers. Passwords are never
/// in there; the proxy password is, and it is not read.
public static class PuttyImport
{
    /// Sessions read from the registry.
    public static HostImportParse FromSessions(IEnumerable<PuttySession> sessions)
    {
        var hosts = new List<ImportedHost>();
        var skipped = 0;
        foreach (var session in sessions)
        {
            if (Host(session.Name, session.Values) is { } host) hosts.Add(host);
            else if (session.Name != "Default Settings") skipped++;
        }
        return new HostImportParse(hosts, skipped);
    }

    /// A `.reg` export's text.
    public static HostImportParse Parse(string text)
    {
        var sessions = new List<PuttySession>();
        string? name = null;
        var values = new Dictionary<string, string>();

        void Finish()
        {
            if (name is not null) sessions.Add(new PuttySession(name, values));
            name = null;
            values = [];
        }

        foreach (var raw in ImportText.Lines(text))
        {
            var line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                Finish();
                var path = line[1..^1];
                // `[-HKEY…]` deletes a key; there is nothing in it to import.
                var marker = path.IndexOf(@"\Sessions\", StringComparison.OrdinalIgnoreCase);
                if (path.StartsWith('-') || marker < 0) continue;
                var encoded = path[(marker + @"\Sessions\".Length)..];
                // A key below a session (some forks keep extra keys) is not a session.
                if (encoded.Length == 0 || encoded.Contains('\\')) continue;
                name = DecodeName(encoded);
                continue;
            }
            if (name is null || !line.StartsWith('"') || Entry(line) is not { } entry) continue;
            values[entry.Key] = entry.Value;
        }
        Finish();
        return FromSessions(sessions);
    }

    public static string DecodeName(string encoded)
    {
        try { return Uri.UnescapeDataString(encoded); }
        catch (UriFormatException) { return encoded; }
    }

    /// `"Key"="value"` or `"Key"=dword:00000016`, with the value as text (a dword in decimal).
    public static (string Key, string Value)? Entry(string line)
    {
        var close = ClosingQuote(line, 1);
        if (close < 0) return null;
        var key = Unescape(line[1..close]);
        var rest = line[(close + 1)..];
        if (!rest.StartsWith('=')) return null;
        rest = rest[1..];
        if (rest.StartsWith('"'))
        {
            var start = close + 3;
            var end = ClosingQuote(line, start);
            return end < 0 ? null : (key, Unescape(line[start..end]));
        }
        if (rest.StartsWith("dword:", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(rest[6..], System.Globalization.NumberStyles.HexNumber, null, out var number))
            return (key, number.ToString());
        return null;
    }

    static int ClosingQuote(string line, int start)
    {
        for (var i = start; i < line.Length; i++)
        {
            if (line[i] == '\\') { i++; continue; }
            if (line[i] == '"') return i;
        }
        return -1;
    }

    static string Unescape(string value)
    {
        var builder = new System.Text.StringBuilder();
        var escaping = false;
        foreach (var c in value)
        {
            if (escaping) { builder.Append(c); escaping = false; }
            else if (c == '\\') escaping = true;
            else builder.Append(c);
        }
        return builder.ToString();
    }

    static ImportedHost? Host(string name, IReadOnlyDictionary<string, string> values)
    {
        var kind = (values.GetValueOrDefault("Protocol") ?? "ssh").ToLowerInvariant() switch
        {
            "ssh" or "ssh-connection" => ImportProtocol.Ssh,
            "telnet" => ImportProtocol.Telnet,
            "rlogin" => ImportProtocol.Rlogin,
            "raw" => ImportProtocol.Raw,
            "serial" => ImportProtocol.Serial,
            _ => ImportProtocol.Other,
        };
        if (kind == ImportProtocol.Serial)
        {
            if (ImportText.Trimmed(values.GetValueOrDefault("SerialLine")) is not { } line) return null;
            var speed = values.GetValueOrDefault("SerialSpeed");
            return new ImportedHost
            {
                Label = name, Address = line, Port = 0, Protocol = ImportProtocol.Serial,
                BaudRate = uint.TryParse(speed, out var baud) ? baud : null,
            };
        }
        if (ImportText.Trimmed(values.GetValueOrDefault("HostName")) is not { } raw) return null;
        var (inlineUser, address) = ImportText.SplitUser(raw);
        ushort port;
        if (values.TryGetValue("PortNumber", out var text))
        {
            if (!ushort.TryParse(text, out port)) return null;
        }
        else
        {
            port = kind.DefaultPort();
        }
        var remarks = new List<string>();
        HostProxyRecord? proxy = null;
        if (values.GetValueOrDefault("ProxyMethod") is { } method && method != "0"
            && ImportText.Trimmed(values.GetValueOrDefault("ProxyHost")) is { } proxyHost)
        {
            var proxyPort = ushort.TryParse(values.GetValueOrDefault("ProxyPort"), out var p) ? p : (ushort)80;
            switch (method)
            {
                case "2" or "3":
                    var user = ImportText.Trimmed(values.GetValueOrDefault("ProxyUsername"));
                    proxy = new HostProxyRecord(method == "2" ? "socks5" : "http", proxyHost, proxyPort, user);
                    if (user is not null) remarks.Add("The proxy password was not imported.");
                    break;
                case "1":
                    remarks.Add($"SOCKS 4 proxy {proxyHost}:{proxyPort} was not imported.");
                    break;
                case "6":
                    remarks.Add($"Jump host {proxyHost} was not imported. Add it under Jump hosts.");
                    break;
                default:
                    remarks.Add($"Proxy {proxyHost} was not imported.");
                    break;
            }
        }
        return new ImportedHost
        {
            Label = name,
            Address = address,
            Port = port,
            Username = ImportText.Trimmed(values.GetValueOrDefault("UserName")) ?? inlineUser,
            Protocol = kind,
            KeyFile = ImportText.Trimmed(values.GetValueOrDefault("PublicKeyFile")),
            AgentForwarding = values.GetValueOrDefault("AgentFwd") == "1",
            Proxy = proxy,
            Remarks = remarks,
        };
    }
}
