using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetKitty.Logic.Vault;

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

public enum ConnectionChannel { Shell, Sftp }

/// One connection, as the Logs section lists it: when, to which host, as whom, how long and how
/// it ended. It holds no secret and nothing from the terminal.
public sealed record ConnectionRecord
{
    public Guid Id { get; init; }
    /// The saved host, or empty for a quick connect.
    public string HostId { get; init; } = "";
    public string HostLabel { get; init; } = "";
    /// `address` or `address:port`.
    public string Address { get; init; } = "";
    public string? Username { get; init; }
    /// The command line of a quick connect, to connect again with.
    public string? QuickConnect { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? ConnectedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ConnectionOutcome Outcome { get; init; }
    /// Why it failed, short and on one line.
    public string? Reason { get; init; }
    public IReadOnlyList<ConnectionChannel> Channels { get; init; } = [];
    /// What the host refused while the connection went on, such as an environment variable.
    public IReadOnlyList<string>? Warnings { get; init; }
    /// `telnet`, `mosh` or `serial`. Null for SSH.
    public string? ProtocolName { get; init; }

    public bool IsOpen => Outcome is ConnectionOutcome.Connecting or ConnectionOutcome.Connected;

    /// "Connected" while up, then how it ended.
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

    /// "ssh", "sftp", or "ssh, sftp": what was opened on the connection.
    public string ProtocolText
    {
        get
        {
            if (!string.IsNullOrEmpty(ProtocolName))
                return ProtocolName == "mosh" && Channels.Contains(ConnectionChannel.Sftp) ? "mosh, sftp" : ProtocolName;
            var sftp = Channels.Contains(ConnectionChannel.Sftp);
            return sftp && !Channels.Contains(ConnectionChannel.Shell) ? "sftp" : sftp ? "ssh, sftp" : "ssh";
        }
    }

    /// "8 Jul 2026", in the user's calendar.
    public string DateText(TimeZoneInfo? zone = null, CultureInfo? culture = null) =>
        Local(StartedAt, zone).ToString("d MMM yyyy", culture ?? CultureInfo.CurrentCulture);

    static DateTimeOffset Local(DateTimeOffset date, TimeZoneInfo? zone) =>
        TimeZoneInfo.ConvertTime(date, zone ?? TimeZoneInfo.Local);

    /// "22:58 – 23:02", "23:56 – 20:09 (+1d)" past midnight, "22:58 – now" while up, and just
    /// the start for an attempt that never connected.
    public string TimeRange(TimeZoneInfo? zone = null)
    {
        var start = Local(StartedAt, zone);
        var startText = start.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (Outcome == ConnectionOutcome.Connected) return $"{startText} – now";
        if (ConnectedAt is null || EndedAt is not { } ended) return startText;
        var end = Local(ended, zone);
        var days = (end.Date - start.Date).Days;
        return $"{startText} – {end.ToString("HH:mm", CultureInfo.InvariantCulture)}" + (days > 0 ? $" (+{days}d)" : "");
    }

    /// How long it was up, or null when it never connected or NetKitty quit before it could tell.
    public string? DurationText(DateTimeOffset? now = null)
    {
        if (ConnectedAt is not { } connected) return null;
        DateTimeOffset end;
        if (Outcome == ConnectionOutcome.Connected) end = now ?? DateTimeOffset.Now;
        else if (EndedAt is { } ended) end = ended;
        else return null;
        return Duration(end - connected);
    }

    /// "under a minute", "4 min", "1 h 12 min", "2 d 3 h".
    public static string Duration(TimeSpan span)
    {
        var minutes = (int)(Math.Max(0, span.TotalSeconds) / 60);
        if (minutes < 1) return "under a minute";
        if (minutes < 60) return $"{minutes} min";
        var hours = minutes / 60;
        if (hours < 24) return minutes % 60 == 0 ? $"{hours} h" : $"{hours} h {minutes % 60} min";
        var days = hours / 24;
        return hours % 24 == 0 ? $"{days} d" : $"{days} d {hours % 24} h";
    }
}

/// The Logs section's store: a JSON file in the data folder, newest first, capped. Connections
/// report to it as they go (the terminal area calls `Begin`, `Connected`, …); nothing here
/// reads the vault.
public sealed class ConnectionHistory
{
    /// Who a connection is to, set before it connects.
    public sealed record Target(string HostId, string HostLabel, string Address, string? Username,
        string? QuickConnect = null, string? ProtocolName = null);

    public const int DefaultLimit = 1000;
    public const int ReasonLimit = 120;

    readonly string? path;
    readonly int limit;
    readonly Func<DateTimeOffset> now;
    List<ConnectionRecord> records = [];
    readonly object gate = new();

    public event EventHandler? Changed;

    /// `path` null keeps it in memory only.
    public ConnectionHistory(string? path, int limit = DefaultLimit, Func<DateTimeOffset>? now = null)
    {
        this.path = path;
        this.limit = limit;
        this.now = now ?? (() => DateTimeOffset.Now);
        Load();
    }

    public IReadOnlyList<ConnectionRecord> Records
    {
        get { lock (gate) return records.ToList(); }
    }

    // MARK: Recording

    public Guid Begin(Target target)
    {
        var record = new ConnectionRecord
        {
            Id = Guid.NewGuid(),
            HostId = target.HostId,
            HostLabel = UntrustedText.SingleLine(target.HostLabel, 120),
            Address = UntrustedText.SingleLine(target.Address, 300),
            Username = target.Username is null ? null : UntrustedText.SingleLine(target.Username, 120),
            QuickConnect = target.QuickConnect,
            StartedAt = now(),
            Outcome = ConnectionOutcome.Connecting,
            ProtocolName = target.ProtocolName,
        };
        lock (gate)
        {
            records.Insert(0, record);
            if (records.Count > limit) records.RemoveRange(limit, records.Count - limit);
        }
        Save();
        return record.Id;
    }

    public void Connected(Guid id) => Update(id, r => r with { Outcome = ConnectionOutcome.Connected, ConnectedAt = now() });

    public void Opened(Guid id, ConnectionChannel channel) =>
        Update(id, r => r.Channels.Contains(channel) ? r : r with { Channels = r.Channels.Append(channel).ToList() });

    /// Something the connection went on without. Each one once, at most ten.
    public void Warned(Guid id, string message)
    {
        var text = ShortReason(message);
        Update(id, r =>
        {
            var warnings = r.Warnings ?? [];
            return warnings.Contains(text) || warnings.Count >= 10 ? r : r with { Warnings = warnings.Append(text).ToList() };
        });
    }

    public void Failed(Guid id, string reason) =>
        Update(id, r => r with { Outcome = ConnectionOutcome.Failed, Reason = ShortReason(reason), EndedAt = now() });

    public void Cancelled(Guid id) => Update(id, r => r with { Outcome = ConnectionOutcome.Cancelled, EndedAt = now() });

    /// The end of a connection that was up. `dropped` when nobody closed it.
    public void Ended(Guid id, bool dropped) => Update(id, r => r.Outcome != ConnectionOutcome.Connected ? r
        : r with { Outcome = dropped ? ConnectionOutcome.Dropped : ConnectionOutcome.Disconnected, EndedAt = now() });

    public void Clear()
    {
        lock (gate) records = [];
        Save();
    }

    // MARK: Reading

    /// Entries holding every word of the query in the host, address, user or result.
    public List<ConnectionRecord> Matching(string query) =>
        Records.Where(r => Words.MatchesAll(query, r.HostLabel, r.Address, r.Username, r.Reason, r.ResultTitle, r.ProtocolText)).ToList();

    /// One line, no longer than a log row has room for.
    public static string ShortReason(string text)
    {
        var line = UntrustedText.SingleLine(text, 400);
        return line.Length > ReasonLimit ? line[..(ReasonLimit - 1)] + "…" : line;
    }

    // MARK: File

    void Update(Guid id, Func<ConnectionRecord, ConnectionRecord> change)
    {
        lock (gate)
        {
            var index = records.FindIndex(r => r.Id == id);
            if (index < 0) return;
            records[index] = change(records[index]);
        }
        Save();
    }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    void Load()
    {
        if (path is null || !File.Exists(path)) return;
        List<ConnectionRecord>? loaded;
        try { loaded = JsonSerializer.Deserialize<List<ConnectionRecord>>(File.ReadAllText(path), Json); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return; }
        if (loaded is null) return;
        // What was open when NetKitty last stopped did not end on its own.
        var changed = false;
        for (var i = 0; i < loaded.Count; i++)
        {
            if (!loaded[i].IsOpen) continue;
            loaded[i] = loaded[i] with
            {
                Outcome = loaded[i].Outcome == ConnectionOutcome.Connected ? ConnectionOutcome.Interrupted : ConnectionOutcome.Cancelled,
            };
            changed = true;
        }
        records = loaded.Take(limit).ToList();
        if (changed) Save();
    }

    void Save()
    {
        Changed?.Invoke(this, EventArgs.Empty);
        if (path is null) return;
        try
        {
            List<ConnectionRecord> snapshot;
            lock (gate) snapshot = records.ToList();
            if (snapshot.Count == 0)
            {
                if (File.Exists(path)) File.Delete(path);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(snapshot, Json));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The log is a convenience: a full disk must not get in the way of connecting.
        }
    }
}
