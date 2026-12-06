using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace NetKitty.Logic.Terminal;

/// How a connection went. Stored as the lower-case name, as on the Mac.
public enum ConnectionOutcome
{
    /// Still signing in.
    Connecting,
    /// Up now.
    Connected,
    Failed,
    Cancelled,
    /// Closed by NetKitty: the last tab on it closed.
    Disconnected,
    /// It was up, and it dropped.
    Dropped,
    /// NetKitty quit, or crashed, while it was open.
    Interrupted,
}

/// What was opened on a connection.
public enum ConnectionChannel { Shell, Sftp }

/// One connection, as the Logs section lists it: when, to which host, as whom, how long and
/// how it ended. It holds no secret and nothing from the terminal: the host's name and
/// address, the user name, and a short reason when it failed.
public sealed record ConnectionRecord
{
    public required Guid Id { get; init; }
    /// The saved host, or empty for a quick connect.
    public required string HostId { get; init; }
    public required string HostLabel { get; init; }
    /// `address` or `address:port`.
    public required string Address { get; init; }
    public string? Username { get; init; }
    /// `user@host:port` for a quick connect, to connect again with.
    public string? QuickConnect { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? ConnectedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
    public required ConnectionOutcome Outcome { get; init; }
    /// Why it failed, short and on one line.
    public string? Reason { get; init; }
    public IReadOnlyList<ConnectionChannel> Channels { get; init; } = [];
    /// What the host refused while the connection went on, such as an environment variable
    /// or agent forwarding. Null in entries older than this field.
    public IReadOnlyList<string>? Warnings { get; init; }
    /// `telnet`, `mosh` or `serial`. Null for SSH, and in entries older than this field.
    public string? ProtocolName { get; init; }

    // How a row reads

    [JsonIgnore]
    public bool IsOpen => Outcome is ConnectionOutcome.Connecting or ConnectionOutcome.Connected;

    /// "Connected" while up, then how it ended.
    [JsonIgnore]
    public string ResultTitle => Outcome switch
    {
        ConnectionOutcome.Connecting => "Connecting",
        ConnectionOutcome.Connected => "Connected",
        ConnectionOutcome.Failed => "Failed",
        ConnectionOutcome.Cancelled => "Cancelled",
        ConnectionOutcome.Disconnected => "Disconnected",
        ConnectionOutcome.Dropped => "Connection dropped",
        _ => "NetKitty quit",
    };

    /// "ssh", "sftp", or "ssh, sftp": what was opened on the connection. Telnet, Mosh and
    /// serial sessions say so.
    [JsonIgnore]
    public string ProtocolText
    {
        get
        {
            var sftp = Channels.Contains(ConnectionChannel.Sftp);
            if (!string.IsNullOrEmpty(ProtocolName))
                return ProtocolName == "mosh" && sftp ? "mosh, sftp" : ProtocolName;
            return sftp && !Channels.Contains(ConnectionChannel.Shell) ? "sftp" : sftp ? "ssh, sftp" : "ssh";
        }
    }

    /// "Jul 8, 2026": the culture's long date, with the month abbreviated and no weekday.
    public string DateText(TimeZoneInfo? timeZone = null, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var pattern = culture.DateTimeFormat.LongDatePattern.Replace("dddd", "").Replace("MMMM", "MMM")
            .Trim(' ', ',', '.');
        return Local(StartedAt, timeZone).ToString(pattern, culture);
    }

    /// "22:58 – 23:02", "23:56 – 20:09 (+1d)" when it ran past midnight, "22:58 – now" while
    /// up, and just the start for an attempt that never connected.
    public string TimeRange(TimeZoneInfo? timeZone = null, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var pattern = culture.DateTimeFormat.ShortTimePattern;
        var start = Local(StartedAt, timeZone);
        var startText = start.ToString(pattern, culture);
        if (Outcome == ConnectionOutcome.Connected) return $"{startText} – now";
        if (ConnectedAt is null || EndedAt is not { } ended) return startText;
        var end = Local(ended, timeZone);
        var days = (end.Date - start.Date).Days;
        return $"{startText} – {end.ToString(pattern, culture)}" + (days > 0 ? $" (+{days}d)" : "");
    }

    static DateTimeOffset Local(DateTimeOffset date, TimeZoneInfo? timeZone) =>
        TimeZoneInfo.ConvertTime(date, timeZone ?? TimeZoneInfo.Local);

    /// How long it was up: "under a minute", "4 min", "1 h 12 min", "2 d 3 h". Null when it
    /// never connected, or when NetKitty quit before it could tell.
    public string? DurationText(DateTimeOffset? now = null)
    {
        if (ConnectedAt is not { } connected) return null;
        DateTimeOffset end;
        if (Outcome == ConnectionOutcome.Connected) end = now ?? DateTimeOffset.Now;
        else if (EndedAt is { } ended) end = ended;
        else return null;
        return Duration((end - connected).TotalSeconds);
    }

    public static string Duration(double seconds)
    {
        var minutes = (int)(Math.Max(0, seconds) / 60);
        if (minutes < 1) return "under a minute";
        if (minutes < 60) return $"{minutes} min";
        var hours = minutes / 60;
        if (hours < 24) return minutes % 60 == 0 ? $"{hours} h" : $"{hours} h {minutes % 60} min";
        var days = hours / 24;
        return hours % 24 == 0 ? $"{days} d" : $"{days} d {hours % 24} h";
    }
}

/// The Logs section's store: a JSON file in the data folder, newest first, capped.
/// Connections report to it as they go; nothing here reads the vault. Call from the UI
/// thread; `PropertyChanged` reports `Records`.
public sealed class ConnectionHistory : ObservableObject
{
    /// Who a connection is to, set by the pool before it connects.
    /// <param name="ProtocolName">`telnet`, `mosh` or `serial`; null for SSH.</param>
    public sealed record Target(
        string HostId, string HostLabel, string Address, string? Username,
        string? QuickConnect = null, string? ProtocolName = null);

    public const int DefaultLimit = 1000;
    public const int ReasonLimit = 120;

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    readonly string? filePath;
    readonly int limit;
    readonly Func<DateTimeOffset> now;
    IReadOnlyList<ConnectionRecord> records = [];

    /// `<data>/connection-history.json`.
    public static string DefaultPath(string dataDirectory) => Path.Combine(dataDirectory, "connection-history.json");

    /// A null `filePath` keeps it in memory only.
    public ConnectionHistory(string? filePath, int limit = DefaultLimit, Func<DateTimeOffset>? now = null)
    {
        this.filePath = filePath;
        this.limit = limit;
        this.now = now ?? (() => DateTimeOffset.Now);
        Load();
    }

    /// Newest first.
    public IReadOnlyList<ConnectionRecord> Records
    {
        get => records;
        private set => SetProperty(ref records, value);
    }

    // Recording

    public Guid Begin(Target target)
    {
        var record = new ConnectionRecord
        {
            Id = Guid.NewGuid(),
            HostId = target.HostId,
            HostLabel = UntrustedText.SingleLine(target.HostLabel, 120),
            Address = UntrustedText.SingleLine(target.Address, 300),
            Username = target.Username is { } user ? UntrustedText.SingleLine(user, 120) : null,
            QuickConnect = target.QuickConnect,
            StartedAt = now(),
            Outcome = ConnectionOutcome.Connecting,
            ProtocolName = target.ProtocolName,
        };
        Records = records.Prepend(record).Take(limit).ToList();
        Save();
        return record.Id;
    }

    public void Connected(Guid id) =>
        Update(id, r => r with { Outcome = ConnectionOutcome.Connected, ConnectedAt = now() });

    public void Opened(Guid id, ConnectionChannel channel) =>
        Update(id, r => r.Channels.Contains(channel) ? null : r with { Channels = [.. r.Channels, channel] });

    /// Something the connection went on without. Each one once, at most ten.
    public void Warned(Guid id, string message)
    {
        var text = ShortReason(message);
        Update(id, r =>
        {
            var warnings = r.Warnings ?? [];
            return warnings.Contains(text) || warnings.Count >= 10 ? null : r with { Warnings = [.. warnings, text] };
        });
    }

    public void Failed(Guid id, string reason) =>
        Update(id, r => r with { Outcome = ConnectionOutcome.Failed, Reason = ShortReason(reason), EndedAt = now() });

    public void Cancelled(Guid id) =>
        Update(id, r => r with { Outcome = ConnectionOutcome.Cancelled, EndedAt = now() });

    /// The end of a connection that was up. `dropped` when nobody closed it.
    public void Ended(Guid id, bool dropped) =>
        Update(id, r => r.Outcome != ConnectionOutcome.Connected
            ? null
            : r with { Outcome = dropped ? ConnectionOutcome.Dropped : ConnectionOutcome.Disconnected, EndedAt = now() });

    public void Clear()
    {
        Records = [];
        Save();
    }

    // Reading

    /// Entries holding every word of the query in the host, address, user or result.
    public IReadOnlyList<ConnectionRecord> Matching(string query)
    {
        var words = TerminalText.Words(query);
        if (words.Length == 0) return records;
        return records.Where(record =>
        {
            var haystack = string.Join(" ", record.HostLabel, record.Address, record.Username ?? "",
                record.Reason ?? "", record.ResultTitle, record.ProtocolText).ToLowerInvariant();
            return words.All(haystack.Contains);
        }).ToList();
    }

    /// One line, no longer than a log row has room for.
    public static string ShortReason(string text)
    {
        var line = UntrustedText.SingleLine(text, 400);
        if (TerminalText.CharacterCount(line) <= ReasonLimit) return line;
        return TerminalText.PrefixCharacters(line, ReasonLimit - 1) + "…";
    }

    // File

    /// `change` returns the new record, or null to leave it.
    void Update(Guid id, Func<ConnectionRecord, ConnectionRecord?> change)
    {
        var index = records.ToList().FindIndex(r => r.Id == id);
        if (index < 0 || change(records[index]) is not { } changed) return;
        var next = records.ToList();
        next[index] = changed;
        Records = next;
        Save();
    }

    void Load()
    {
        if (filePath is null || !File.Exists(filePath)) return;
        List<ConnectionRecord>? loaded;
        try { loaded = JsonSerializer.Deserialize<List<ConnectionRecord>>(File.ReadAllBytes(filePath), Json); }
        catch (Exception) { return; }
        if (loaded is null) return;
        // What was open when NetKitty last stopped did not end on its own.
        var changed = false;
        for (var index = 0; index < loaded.Count; index++)
        {
            var record = loaded[index];
            record = record with { Channels = record.Channels ?? [] };
            if (record.IsOpen)
            {
                record = record with
                {
                    Outcome = record.Outcome == ConnectionOutcome.Connected
                        ? ConnectionOutcome.Interrupted : ConnectionOutcome.Cancelled,
                };
                changed = true;
            }
            loaded[index] = record;
        }
        records = loaded.Take(limit).ToList();
        if (changed) Save();
    }

    void Save()
    {
        if (filePath is null) return;
        try
        {
            if (records.Count == 0)
            {
                File.Delete(filePath);
                return;
            }
            var directory = Path.GetDirectoryName(Path.GetFullPath(filePath))!;
            ShellHistory.CreatePrivateDirectory(directory);
            var temporary = filePath + ".tmp";
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(records, Json));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temporary, filePath, true);
        }
        catch (Exception)
        {
            // The log is a convenience: a full disk must not get in the way of connecting.
        }
    }
}
