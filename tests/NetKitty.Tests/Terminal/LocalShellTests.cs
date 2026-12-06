using System.Collections.Concurrent;
using System.Text;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Terminal;
using Xunit;

namespace NetKitty.Tests.Terminal;

public class LocalShellTests
{
    static ConnectionPool Pool(StreamOpener? local) => new()
    {
        Connector = new FakeConnector(), Vault = new FakeVault(),
        Settings = new TerminalSettings(new MemoryPreferenceStore()), LocalShell = local,
    };

    [Fact]
    public void ALocalTerminalRunsTheShellAndIsNotLogged() => UiLoop.Run(async () =>
    {
        FakeChannel? channel = null;
        var pool = Pool((cols, rows, term, d, _) => Task.FromResult<ITerminalChannel>(channel = new FakeChannel(d, cols, rows, term)));
        var route = Assert.IsType<SessionRoute.Stream>(pool.Route(LocalShellChannel.HostId));
        Assert.Equal(StreamKind.Local, route.Target.Kind);
        Assert.Null(route.Target.History);

        var tab = pool.Open(LocalShellChannel.HostId, LocalShellChannel.Label);
        var screen = new FakeScreen();
        tab.Focused.Screen.Attach(screen);
        await tab.Focused.Start();
        Assert.IsType<SessionPhase.Running>(tab.Focused.Phase);
        Assert.Equal(SessionTransport.Local, tab.Focused.Transport);
        Assert.Equal("A shell on this PC", ConnectionScreen.Subtitle(tab.Focused));
        Assert.Equal("Local Terminal", tab.Title);

        channel!.Output.OnOutput("PS C:\\> "u8.ToArray());
        channel.Output.OnClosed(0);
        await UiLoop.Until(() => tab.Focused.Phase is SessionPhase.Ended);
        Assert.Equal("PS C:\\> ", screen.Text);
    });

    [Fact]
    public void WithoutAPseudoConsoleALocalTerminalSaysWhy() => UiLoop.Run(async () =>
    {
        var pool = Pool(null);
        var tab = pool.Open(LocalShellChannel.HostId, LocalShellChannel.Label);
        await tab.Focused.Start();
        Assert.IsType<SessionPhase.Failed>(tab.Focused.Phase);
    });

    /// A real pseudo console: no window, only pipes. Windows only.
    [Fact]
    public async Task APseudoConsoleRunsACommand()
    {
        if (!OperatingSystem.IsWindows()) return;
        var output = new Collector();
        var channel = LocalShellChannel.Start(80, 24, output, "cmd.exe /d /c echo nk-local-ok");
        var status = await output.Closed.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await channel.Close();
        Assert.Equal(0u, status);
        Assert.Contains("nk-local-ok", output.Text);
    }

    [Fact]
    public async Task ClosingEndsTheShell()
    {
        if (!OperatingSystem.IsWindows()) return;
        var output = new Collector();
        var channel = LocalShellChannel.Start(80, 24, output, "cmd.exe /d /k");
        await channel.Resize(100, 30);
        await channel.Write("echo typed-ok\r"u8.ToArray());
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!output.Text.Contains("typed-ok") && DateTime.UtcNow < deadline) await Task.Delay(20);
        Assert.Contains("typed-ok", output.Text);
        await channel.Close();
        await output.Closed.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    sealed class Collector : TerminalDelegate
    {
        readonly ConcurrentQueue<byte[]> chunks = new();
        public readonly TaskCompletionSource<uint?> Closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Text => Encoding.UTF8.GetString(chunks.SelectMany(c => c).ToArray());
        public void OnOutput(byte[] bytes) => chunks.Enqueue(bytes);
        public void OnClosed(uint? exitStatus) => Closed.TrySetResult(exitStatus);
    }
}
