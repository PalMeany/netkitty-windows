using System.Xml;
using System.Xml.Linq;

namespace NetKitty.Logic.Import;

/// MobaXterm's "Export all sessions to file": an INI file with one `[Bookmarks…]` section per
/// folder. `SubRep` is the folder's path with backslashes, and each other line is a session:
/// `name=#icon#type%host%port%user%…#terminal settings#…`.
public static class MobaXtermImport
{
    public static HostImportParse Parse(string text)
    {
        var hosts = new List<ImportedHost>();
        var skipped = 0;
        var inBookmarks = false;
        IReadOnlyList<string> folder = [];
        foreach (var raw in ImportText.Lines(text))
        {
            var line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var section = line[1..^1].ToLowerInvariant();
                inBookmarks = section == "bookmarks" || section.StartsWith("bookmarks_");
                folder = [];
                continue;
            }
            var equals = line.IndexOf('=');
            if (!inBookmarks || equals < 0) continue;
            var key = line[..equals].Trim();
            var value = line[(equals + 1)..].Trim();
            switch (key)
            {
                case "SubRep":
                    folder = value.Split('\\').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
                    break;
                case "ImgNum":
                    break;
                default:
                    if (!value.StartsWith('#')) break;
                    if (Session(key, value, folder) is { } host) hosts.Add(host);
                    else skipped++;
                    break;
            }
        }
        return new HostImportParse(hosts, skipped);
    }

    /// MobaXterm's session types, in the order of its New Session dialog.
    public static ImportProtocol Kind(string code) => code switch
    {
        "0" => ImportProtocol.Ssh,
        "1" => ImportProtocol.Telnet,
        "4" => ImportProtocol.Rdp,
        "5" => ImportProtocol.Vnc,
        "8" => ImportProtocol.Serial,
        _ => ImportProtocol.Other,
    };

    static ImportedHost? Session(string name, string value, IReadOnlyList<string> folder)
    {
        var parts = value.Split('#');
        // "", icon, connection, terminal settings, …
        if (parts.Length < 3) return null;
        var fields = parts[2].Split('%');
        if (fields.Length < 2) return null;
        var kind = Kind(fields[0]);
        if (ImportText.Trimmed(fields[1]) is not { } address) return null;
        if (kind == ImportProtocol.Serial)
            return new ImportedHost { Label = name, Address = address, Port = 0, GroupPath = folder, Protocol = ImportProtocol.Serial };
        var port = kind.DefaultPort();
        if (fields.Length > 2 && ImportText.Trimmed(fields[2]) is { } text)
        {
            if (!ushort.TryParse(text, out port)) return null;
        }
        return new ImportedHost
        {
            Label = name,
            Address = address,
            Port = port,
            Username = fields.Length > 3 ? ImportText.Trimmed(fields[3]) : null,
            GroupPath = folder,
            Protocol = kind,
            KeyFile = kind == ImportProtocol.Ssh ? fields.Skip(4).FirstOrDefault(LooksLikeKeyFile) : null,
        };
    }

    static bool LooksLikeKeyFile(string field)
    {
        var lower = field.ToLowerInvariant();
        var path = lower.Contains('\\') || lower.Contains('/') || lower.StartsWith('_');
        return path && new[] { ".ppk", ".pem", ".key", "id_rsa", "id_ed25519", "id_ecdsa" }.Any(lower.EndsWith);
    }
}

/// SecureCRT's Export Settings as XML: `<VanDyke><key name="Sessions"><key name="Production">
/// <key name="web-1"><string name="Hostname">…`. A key with a host name is a session; any other
/// key below Sessions is a folder. External entities and DTDs are never processed.
public static class SecureCrtImport
{
    public static HostImportParse Parse(byte[] data)
    {
        XDocument document;
        try
        {
            using var stream = new MemoryStream(data);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            });
            document = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            throw HostImportException.Unreadable();
        }
        var sessions = document.Descendants("key").FirstOrDefault(k => (string?)k.Attribute("name") == "Sessions")
            ?? throw HostImportException.NothingFound(HostImportSource.SecureCrt.Title());
        var hosts = new List<ImportedHost>();
        var skipped = 0;
        Walk(sessions, [], hosts, ref skipped);
        return new HostImportParse(hosts, skipped);
    }

    static void Walk(XElement node, IReadOnlyList<string> folder, List<ImportedHost> hosts, ref int skipped)
    {
        foreach (var key in node.Elements("key"))
        {
            var name = (string?)key.Attribute("name");
            if (name is null || name.StartsWith("__")) continue;
            var values = Values(key);
            if (values.ContainsKey("Hostname") || values.ContainsKey("Protocol Name"))
            {
                // The root Default session is the template for new ones, not a host.
                if (folder.Count == 0 && name == "Default") continue;
                if (Session(name, values, folder) is { } host) hosts.Add(host);
                else skipped++;
            }
            else
            {
                Walk(key, folder.Append(name).ToList(), hosts, ref skipped);
            }
        }
    }

    static Dictionary<string, string> Values(XElement key)
    {
        var values = new Dictionary<string, string>();
        foreach (var child in key.Elements().Where(e => e.Name == "string" || e.Name == "dword"))
            if ((string?)child.Attribute("name") is { } name) values[name] = child.Value.Trim();
        return values;
    }

    static ImportedHost? Session(string name, Dictionary<string, string> values, IReadOnlyList<string> folder)
    {
        var protocolName = (values.GetValueOrDefault("Protocol Name") ?? "ssh2").ToLowerInvariant();
        var kind = protocolName switch
        {
            "ssh2" or "ssh1" => ImportProtocol.Ssh,
            "telnet" or "telnet/ssl" => ImportProtocol.Telnet,
            "rlogin" => ImportProtocol.Rlogin,
            "raw" => ImportProtocol.Raw,
            "serial" => ImportProtocol.Serial,
            _ => ImportProtocol.Other,
        };
        if (kind == ImportProtocol.Serial)
        {
            if (ImportText.Trimmed(values.GetValueOrDefault("Com Port")) is not { } line) return null;
            return new ImportedHost
            {
                Label = name, Address = line, Port = 0, GroupPath = folder, Protocol = ImportProtocol.Serial,
                BaudRate = uint.TryParse(values.GetValueOrDefault("Baud Rate"), out var baud) ? baud : null,
            };
        }
        if (ImportText.Trimmed(values.GetValueOrDefault("Hostname")) is not { } address) return null;
        var portKey = protocolName switch { "ssh2" => "[SSH2] Port", "ssh1" => "[SSH1] Port", _ => "Port" };
        var port = kind.DefaultPort();
        if (ImportText.Trimmed(values.GetValueOrDefault(portKey)) is { } text)
        {
            if (!ushort.TryParse(text, out port)
                && !ushort.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out port)) return null;
        }
        var remarks = new List<string>();
        if (protocolName == "ssh1") remarks.Add("SSH 1 is not supported; this connects with SSH 2.");
        if (ImportText.Trimmed(values.GetValueOrDefault("Firewall Name")) is { } firewall && firewall != "None")
            remarks.Add($"Firewall {firewall} was not imported.");
        // `C:\keys\id_rsa::rawkey`: the path, then how SecureCRT reads it.
        var identity = ImportText.Trimmed(values.GetValueOrDefault("Identity Filename V2"));
        return new ImportedHost
        {
            Label = name,
            Address = address,
            Port = port,
            Username = ImportText.Trimmed(values.GetValueOrDefault("Username")),
            GroupPath = folder,
            Protocol = kind,
            KeyFile = identity?.Split("::")[0],
            Remarks = remarks,
        };
    }
}

/// Hosts from a spreadsheet: `label,address,port,username,group,tags`, one host per row. A
/// header row is found by its names, in any order and with common other names. With no header
/// the columns are taken in that order. Groups nest with a slash and tags split with a
/// semicolon. A semicolon or tab file works too.
public static class CsvHostImport
{
    public enum Column { Label, Address, Port, Username, Group, Tags, Protocol }

    public static readonly IReadOnlyDictionary<string, Column> HeaderNames = new Dictionary<string, Column>
    {
        ["label"] = Column.Label, ["name"] = Column.Label, ["title"] = Column.Label, ["alias"] = Column.Label,
        ["address"] = Column.Address, ["host"] = Column.Address, ["hostname"] = Column.Address, ["ip"] = Column.Address,
        ["server"] = Column.Address, ["port"] = Column.Port,
        ["username"] = Column.Username, ["user"] = Column.Username, ["login"] = Column.Username,
        ["group"] = Column.Group, ["folder"] = Column.Group, ["path"] = Column.Group,
        ["tags"] = Column.Tags, ["tag"] = Column.Tags, ["protocol"] = Column.Protocol,
    };

    /// A file to fill in, with example rows.
    public const string Template = "label,address,port,username,group,tags\r\n"
        + "web-1,203.0.113.10,22,ubuntu,Production/Web,nginx;web\r\n"
        + "db,db.example.com,2222,postgres,Production,database\r\n";

    public static HostImportParse Parse(string text)
    {
        var rows = Rows(text).Where(r => r.Any(c => c.Trim().Length > 0)).ToList();
        if (rows.Count == 0) return new HostImportParse([]);
        IReadOnlyList<Column?> columns = [Column.Label, Column.Address, Column.Port, Column.Username, Column.Group, Column.Tags];
        if (Header(rows[0]) is { } header)
        {
            columns = header;
            rows.RemoveAt(0);
        }
        var hosts = new List<ImportedHost>();
        var skipped = 0;
        foreach (var row in rows)
        {
            var cells = new Dictionary<Column, string>();
            for (var i = 0; i < row.Count && i < columns.Count; i++)
                if (columns[i] is { } column && ImportText.Trimmed(row[i]) is { } value) cells[column] = value;
            if (Host(cells) is { } host) hosts.Add(host);
            else skipped++;
        }
        return new HostImportParse(hosts, skipped);
    }

    /// The columns a header row names, or null when the row is data.
    public static IReadOnlyList<Column?>? Header(IReadOnlyList<string> row)
    {
        var columns = row.Select(c => HeaderNames.TryGetValue(c.Trim().ToLowerInvariant(), out var col) ? col : (Column?)null).ToList();
        return columns.Contains(Column.Address) ? columns : null;
    }

    static ImportedHost? Host(Dictionary<Column, string> cells)
    {
        if ((cells.GetValueOrDefault(Column.Address) ?? cells.GetValueOrDefault(Column.Label)) is not { } address) return null;
        var user = cells.GetValueOrDefault(Column.Username);
        ushort? port = null;
        if (address.Contains('@'))
        {
            var split = ImportText.SplitUser(address);
            address = split.Host;
            user ??= split.User;
        }
        // host:port, but not a bare IPv6 address.
        var colon = address.LastIndexOf(':');
        if (address.Count(c => c == ':') == 1 && ushort.TryParse(address[(colon + 1)..], out var inline))
        {
            port = inline;
            address = address[..colon];
        }
        if (address.StartsWith('[') && address.EndsWith(']')) address = address[1..^1];
        // A host name or address has no spaces; a row of prose is not a host.
        if (address.Length == 0 || address.Any(char.IsWhiteSpace)) return null;
        var kind = (cells.GetValueOrDefault(Column.Protocol) ?? "ssh").ToLowerInvariant() switch
        {
            "ssh" or "ssh2" or "sftp" => ImportProtocol.Ssh,
            "telnet" => ImportProtocol.Telnet,
            "rlogin" => ImportProtocol.Rlogin,
            "raw" => ImportProtocol.Raw,
            "serial" => ImportProtocol.Serial,
            "rdp" => ImportProtocol.Rdp,
            "vnc" => ImportProtocol.Vnc,
            _ => ImportProtocol.Other,
        };
        if (cells.TryGetValue(Column.Port, out var text))
        {
            if (!ushort.TryParse(text, out var number)) return null;
            port = number;
        }
        return new ImportedHost
        {
            Label = cells.GetValueOrDefault(Column.Label) ?? address,
            Address = address,
            Port = port ?? kind.DefaultPort(),
            Username = user,
            GroupPath = (cells.GetValueOrDefault(Column.Group) ?? "").Split('/', '\\').Select(p => p.Trim()).Where(p => p.Length > 0).ToList(),
            Protocol = kind,
            Tags = (cells.GetValueOrDefault(Column.Tags) ?? "").Split(';', '|', ',').Select(p => p.Trim()).Where(p => p.Length > 0).ToList(),
        };
    }

    /// RFC 4180 rows: quoted cells may hold the separator, doubled quotes, and line breaks.
    public static List<List<string>> Rows(string text)
    {
        var separator = Separator(text);
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new System.Text.StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                    else quoted = false;
                }
                else cell.Append(c);
                continue;
            }
            if (c == '"' && cell.Length == 0) quoted = true;
            else if (c == separator) { row.Add(cell.ToString()); cell.Clear(); }
            else if (c is '\n' or '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cell.ToString());
                rows.Add(row);
                row = [];
                cell.Clear();
            }
            else cell.Append(c);
        }
        if (cell.Length > 0 || row.Count > 0)
        {
            row.Add(cell.ToString());
            rows.Add(row);
        }
        return rows;
    }

    /// Comma, semicolon or tab: whichever the first line has most of, outside quotes.
    public static char Separator(string text)
    {
        var counts = new Dictionary<char, int> { [','] = 0, [';'] = 0, ['\t'] = 0 };
        var quoted = false;
        foreach (var c in text)
        {
            if (c == '"') quoted = !quoted;
            if (!quoted && c is '\n' or '\r') break;
            if (!quoted && counts.ContainsKey(c)) counts[c]++;
        }
        var best = counts.OrderByDescending(p => p.Value).ThenBy(p => p.Key == ',' ? 0 : 1).First();
        return best.Value > 0 ? best.Key : ',';
    }
}
