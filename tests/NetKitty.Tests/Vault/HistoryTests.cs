using NetKitty.Logic.Vault;
using Xunit;

namespace NetKitty.Tests.Vault;

public class HistoryTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("nk-history-").FullName;
    public void Dispose() => Directory.Delete(dir, true);

    DateTimeOffset now = new(2026, 7, 8, 22, 58, 0, TimeSpan.Zero);

    [Fact]
    public void RecordsAConnectionFromStartToEnd()
    {
        var path = Path.Combine(dir, "log.json");
        var history = new ConnectionHistory(path, now: () => now);
        var id = history.Begin(new ConnectionHistory.Target("h1", "web‮", "192.0.2.1", "root"));
        now = now.AddMinutes(1);
        history.Connected(id);
        history.Opened(id, ConnectionChannel.Shell);
        history.Opened(id, ConnectionChannel.Sftp);
        history.Warned(id, "LANG refused");
        history.Warned(id, "LANG refused");
        now = now.AddMinutes(73);
        history.Ended(id, dropped: false);
        var record = history.Records.Single();
        Assert.Equal("web", record.HostLabel);
        Assert.Equal("Disconnected", record.ResultTitle);
        Assert.Equal("ssh, sftp", record.ProtocolText);
        Assert.Equal("1 h 13 min", record.DurationText());
        Assert.Equal(["LANG refused"], record.Warnings);
        Assert.Equal("22:58 – 00:12 (+1d)", record.TimeRange(TimeZoneInfo.Utc));
        Assert.Single(new ConnectionHistory(path).Records); // kept on disk
    }

    [Fact]
    public void WhatWasOpenWhenNetKittyStoppedEndsAsInterrupted()
    {
        var path = Path.Combine(dir, "log.json");
        var history = new ConnectionHistory(path, now: () => now);
        var up = history.Begin(new ConnectionHistory.Target("h1", "a", "a", null));
        history.Connected(up);
        history.Begin(new ConnectionHistory.Target("h2", "b", "b", null));
        var reloaded = new ConnectionHistory(path).Records;
        Assert.Equal([ConnectionOutcome.Cancelled, ConnectionOutcome.Interrupted], reloaded.Select(r => r.Outcome));
    }

    [Fact]
    public void CapsSearchesAndClears()
    {
        var history = new ConnectionHistory(null, limit: 3, now: () => now);
        for (var i = 0; i < 5; i++) history.Begin(new ConnectionHistory.Target($"h{i}", $"host{i}", "addr", null));
        Assert.Equal(3, history.Records.Count);
        Assert.Equal("host4", history.Records[0].HostLabel);
        var failed = history.Records[0].Id;
        history.Failed(failed, new string('x', 300));
        Assert.Equal(120, history.Records[0].Reason!.Length);
        Assert.Single(history.Matching("failed host4"));
        history.Clear();
        Assert.Empty(history.Records);
    }

    [Theory]
    [InlineData(30, "under a minute")]
    [InlineData(240, "4 min")]
    [InlineData(3600, "1 h")]
    [InlineData(2 * 86400 + 3 * 3600, "2 d 3 h")]
    public void Durations(int seconds, string text) => Assert.Equal(text, ConnectionRecord.Duration(TimeSpan.FromSeconds(seconds)));
}
