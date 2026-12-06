using NetKitty.Core.Ffi;
using Xunit;

namespace NetKitty.Tests.Terminal;

/// The core's serial support on this OS. On Windows the ports are COM ports; the list may be
/// empty on a PC with none.
public class SerialPortsTests
{
    [Fact]
    public void TheCoreListsThisMachinesPorts()
    {
        var ports = NetkittyFfiMethods.ListSerialPorts();
        if (OperatingSystem.IsWindows())
            Assert.All(ports, port => Assert.Contains("COM", port.Path, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(115200u, NetkittyFfiMethods.CommonBaudRates());
    }

    [Fact]
    public async Task APortThatIsNotThereFailsAsASerialError()
    {
        var path = OperatingSystem.IsWindows() ? "COM250" : "/dev/nk-no-such-port";
        await Assert.ThrowsAsync<CoreException.SerialFailed>(() =>
            NetkittyFfiMethods.OpenSerialPort(new SerialSettings(path), new NullDelegate()));
    }

    sealed class NullDelegate : TerminalDelegate
    {
        public void OnOutput(byte[] bytes) { }
        public void OnClosed(uint? exitStatus) { }
    }
}
