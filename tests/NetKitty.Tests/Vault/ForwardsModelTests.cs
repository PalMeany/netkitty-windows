using NetKitty.Logic.Forwards;
using NetKitty.Logic.Vault;
using Xunit;

namespace NetKitty.Tests.Vault;

public class ForwardsModelTests
{
    sealed class FakeConnection : IForwardConnection
    {
        public bool Closed;
        public int Started;
        public bool IsClosed => Closed;
        public Task<IForwardHandle> StartSavedForward(string forwardId)
        {
            Started++;
            if (forwardId == "bad") throw new InvalidOperationException("refused");
            return Task.FromResult<IForwardHandle>(new FakeHandle());
        }
        public Task Close() { Closed = true; return Task.CompletedTask; }
    }

    sealed class FakeHandle : IForwardHandle
    {
        public bool Stopped;
        public ushort Port => 15432;
        public Task Stop() { Stopped = true; return Task.CompletedTask; }
    }

    sealed class FakeConnector : IForwardConnector
    {
        public int Connects;
        public readonly FakeConnection Connection = new();
        public Exception? Fail;
        public async Task<IForwardConnection> Connect(string hostId, CancellationToken cancel)
        {
            Connects++;
            await Task.Yield();
            if (Fail is not null) throw Fail;
            return Connection;
        }
    }

    static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    [Fact]
    public async Task StartsSharesTheConnectionAndStops()
    {
        var connector = new FakeConnector();
        var model = new ForwardsModel(connector, TimeSpan.FromMilliseconds(20));
        model.Start(Drafts.Forward("h") with { Id = "one" });
        model.Start(Drafts.Forward("h") with { Id = "two" });
        Assert.IsType<ForwardStatus.Connecting>(model.Status("one"));
        await Until(() => model.Status("one") is ForwardStatus.Running && model.Status("two") is ForwardStatus.Running);
        Assert.Equal(15432, ((ForwardStatus.Running)model.Status("one")).Port);
        Assert.Equal(1, connector.Connects);
        model.Stop("one");
        Assert.IsType<ForwardStatus.Stopped>(model.Status("one"));
        Assert.False(connector.Connection.Closed); // "two" still uses it
        model.Stop("two");
        await Until(() => connector.Connection.Closed);
    }

    [Fact]
    public async Task AFailureSaysWhy()
    {
        var model = new ForwardsModel(new FakeConnector { Fail = new InvalidOperationException(CoreForwardConnector.UnknownHostMessage) });
        model.Start(Drafts.Forward("h") with { Id = "one" });
        await Until(() => model.Status("one") is ForwardStatus.Failed);
        Assert.Equal(CoreForwardConnector.UnknownHostMessage, ((ForwardStatus.Failed)model.Status("one")).Message);
        Assert.False(model.IsActive("one"));
    }

    [Fact]
    public async Task ADroppedConnectionFailsItsForwards()
    {
        var connector = new FakeConnector();
        var model = new ForwardsModel(connector, TimeSpan.FromMilliseconds(20));
        model.Start(Drafts.Forward("h") with { Id = "one" });
        await Until(() => model.Status("one") is ForwardStatus.Running);
        connector.Connection.Closed = true;
        await Until(() => model.Status("one") is ForwardStatus.Failed);
        Assert.Equal("The connection dropped.", ((ForwardStatus.Failed)model.Status("one")).Message);
    }
}
