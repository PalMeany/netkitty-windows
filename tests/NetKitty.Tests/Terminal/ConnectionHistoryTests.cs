using System.Globalization;
using NetKitty.Logic.Terminal;
using Xunit;

namespace NetKitty.Tests.Terminal;

public class ConnectionHistoryTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("nk-history-").FullName;
    public void Dispose() => Directory.Delete(folder, true);

    DateTimeOffset clock = DateTimeOffset.FromUnixTimeSeconds(1_780_000_000);
    readonly ConnectionHistory.Target target = new("h1", "web-1", "192.0.2.11", "root");

    ConnectionHistory Store(string? path = null, int limit = ConnectionHistory.DefaultLimit) =>
        new(path, limit, () => clock);

    [Fact]
    public void AConnectionGoesFromConnectingToDisconnected()
    {
        var history = Store();
        var id = history.Begin(target);
        Assert.Equal(ConnectionOutcome.Connecting, history.Records[0].Outcome);
        clock = clock.AddSeconds(5);
        history.Connected(id);
        history.Opened(id, ConnectionChannel.Shell);
        history.Opened(id, ConnectionChannel.Sftp);
        history.Opened(id, ConnectionChannel.Shell);
        Assert.Equal("Connected", history.Records[0].ResultTitle);
        Assert.Equal("ssh, sftp", history.Records[0].ProtocolText);
        clock = clock.AddSeconds(4 * 3600 + 12 * 60);
        history.Ended(id, dropped: false);
        var record = history.Records[0];
        Assert.Equal(ConnectionOutcome.Disconnected, record.Outcome);
        Assert.Equal("4 h 12 min", record.DurationText());
        Assert.Equal("root", record.Username);
        // Ending twice changes nothing.
        history.Ended(id, dropped: true);
        Assert.Equal(ConnectionOutcome.Disconnected, history.Records[0].Outcome);
    }

    [Fact]
    public void FailuresKeepAShortReasonOnOneLine()
    {
        var history = Store();
        var id = history.Begin(target);
        history.Failed(id, "Permission denied\n(publickey)\u001B[31m" + new string('x', 300));
        var record = history.Records[0];
        Assert.Equal(ConnectionOutcome.Failed, record.Outcome);
        Assert.False(record.Reason!.Contains('\n'));
        Assert.False(record.Reason!.Contains('\u001B'));
        Assert.True(record.Reason!.Length <= ConnectionHistory.ReasonLimit);
        Assert.EndsWith("…", record.Reason);
        Assert.Null(record.DurationText());
        Assert.Equal("ssh", record.ProtocolText);
    }

    [Fact]
    public void WarningsAndCancelling()
    {
        var history = Store();
        var id = history.Begin(target with { ProtocolName = "mosh" });
        history.Warned(id, "The server refused LANG.");
        history.Warned(id, "The server refused LANG.");
        for (var n = 0; n < 20; n++) history.Warned(id, $"w{n}");
        Assert.Equal(10, history.Records[0].Warnings!.Count);
        history.Opened(id, ConnectionChannel.Sftp);
        Assert.Equal("mosh, sftp", history.Records[0].ProtocolText);
        history.Cancelled(id);
        Assert.Equal("Cancelled", history.Records[0].ResultTitle);
        Assert.False(history.Records[0].IsOpen);
        history.Connected(Guid.NewGuid()); // an unknown entry is left alone
    }

    [Fact]
    public void NewestFirstAndCapped()
    {
        var history = Store(limit: 3);
        for (var n = 0; n < 5; n++) history.Begin(target with { HostLabel = $"host-{n}" });
        Assert.Equal(["host-4", "host-3", "host-2"], history.Records.Select(r => r.HostLabel));
    }

    [Fact]
    public void KeptInAPrivateFileAndTidiedOnLoad()
    {
        var path = Path.Combine(folder, "data", ConnectionHistory.DefaultPath("").TrimStart('/', '\\'));
        var history = Store(path);
        var open = history.Begin(target);
        history.Connected(open);
        history.Begin(target);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        var text = File.ReadAllText(path);
        Assert.Contains("web-1", text);
        Assert.Contains("\"outcome\":\"connecting\"", text);

        // As after a quit: whatever was open did not end on its own.
        var reopened = Store(path);
        Assert.Equal([ConnectionOutcome.Cancelled, ConnectionOutcome.Interrupted], reopened.Records.Select(r => r.Outcome));
        Assert.Equal("NetKitty quit", reopened.Records[1].ResultTitle);
        Assert.Null(reopened.Records[1].DurationText());
        Assert.Equal(clock, reopened.Records[1].ConnectedAt);
        Assert.Equal(open, reopened.Records[1].Id);

        reopened.Clear();
        Assert.Empty(reopened.Records);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void ADamagedFileCountsAsEmpty()
    {
        var path = Path.Combine(folder, "connection-history.json");
        File.WriteAllText(path, "{not json");
        Assert.Empty(Store(path).Records);
    }

    [Fact]
    public void ReadsTheMacsFileFormat()
    {
        var path = Path.Combine(folder, "connection-history.json");
        File.WriteAllText(path, """
            [{"id":"E621E1F8-C36C-495A-93FC-0C247A3E6E5F","hostId":"h1","hostLabel":"web-1","address":"192.0.2.11",
              "startedAt":"2026-07-08T23:58:00Z","connectedAt":"2026-07-08T23:58:10Z","endedAt":"2026-07-09T00:10:10Z",
              "outcome":"dropped","channels":["shell","sftp"],"protocolName":"telnet"}]
            """);
        var record = Assert.Single(Store(path).Records);
        Assert.Equal(ConnectionOutcome.Dropped, record.Outcome);
        Assert.Equal("Connection dropped", record.ResultTitle);
        Assert.Equal("telnet", record.ProtocolText);
        Assert.Equal("12 min", record.DurationText());
        Assert.Null(record.Username);
    }

    [Fact]
    public void SearchLooksAtHostAddressUserAndResult()
    {
        var history = Store();
        history.Begin(target);
        var failed = history.Begin(target with { HostLabel = "db", Address = "198.51.100.7:2222", Username = "postgres" });
        history.Failed(failed, "Connection refused");
        Assert.Equal(2, history.Matching("").Count);
        Assert.Equal(["db"], history.Matching("refused").Select(r => r.HostLabel));
        Assert.Equal(["web-1"], history.Matching("ROOT web").Select(r => r.HostLabel));
        Assert.Equal(["db"], history.Matching("2222 failed").Select(r => r.HostLabel));
        Assert.Empty(history.Matching("nothing"));
    }

    [Fact]
    public void TimesReadAsTermiusShowsThem()
    {
        var start = DateTimeOffset.FromUnixTimeSeconds(1_783_555_080); // 2026-07-08 23:58 UTC
        var record = new ConnectionRecord
        {
            Id = Guid.NewGuid(), HostId = "", HostLabel = "x", Address = "x", StartedAt = start,
            ConnectedAt = start.AddSeconds(10), EndedAt = start.AddSeconds(10 + 20 * 3600),
            Outcome = ConnectionOutcome.Disconnected,
        };
        var english = CultureInfo.GetCultureInfo("en-US");
        // ICU may put a narrow no-break space before AM and PM.
        static string Plain(string text) => text.Replace(' ', ' ').Replace(' ', ' ');
        Assert.Equal("11:58 PM – 7:58 PM (+1d)", Plain(record.TimeRange(TimeZoneInfo.Utc, english)));
        Assert.Equal("Jul 8, 2026", record.DateText(TimeZoneInfo.Utc, english));
        Assert.Equal("20 h", record.DurationText());
        record = record with { Outcome = ConnectionOutcome.Connected, EndedAt = null };
        Assert.Equal("11:58 PM – now", Plain(record.TimeRange(TimeZoneInfo.Utc, english)));
        Assert.Equal("1 min", record.DurationText(start.AddSeconds(70)));
        record = record with { Outcome = ConnectionOutcome.Failed, ConnectedAt = null };
        Assert.Equal("11:58 PM", Plain(record.TimeRange(TimeZoneInfo.Utc, english)));
        Assert.Equal("under a minute", ConnectionRecord.Duration(20));
        Assert.Equal("2 d 3 h", ConnectionRecord.Duration(2 * 86400 + 3 * 3600));
    }
}
