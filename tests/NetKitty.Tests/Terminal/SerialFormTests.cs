using NetKitty.Core.Ffi;
using NetKitty.Logic.Terminal;
using Xunit;

namespace NetKitty.Tests.Terminal;

/// Serial connections, with no port ever opened: ports are listed by a fake.
public class SerialFormTests
{
    static SerialPortRecord Port(string path, string? product = null, string? manufacturer = null) =>
        new(path, SerialPortKind.Usb, 0x0403, 0x6001, null, manufacturer, product);

    [Fact]
    public void FormRoundTripKeepsWhatItDoesNotEdit()
    {
        var saved = new SerialHostRecord(Id: "s1", Label: "Console", Path: "COM3")
        {
            Tags = ["lab"], Notes = "rack 3", GroupId = "g1", Parity = "mark", ExtraJson = """{"future":1}""",
        };
        var form = new SerialForm(saved);
        Assert.Equal("mark", form.Parity); // a value from a newer version stays
        form.BaudRate = 115_200;
        form.LocalEcho = true;
        var record = form.Record(saved);
        Assert.Equal("s1", record.Id);
        Assert.Equal(["lab"], record.Tags);
        Assert.Equal("rack 3", record.Notes);
        Assert.Equal("g1", record.GroupId);
        Assert.Equal("""{"future":1}""", record.ExtraJson);
        Assert.Equal(115_200u, record.BaudRate);
        Assert.True(record.LocalEcho);
        Assert.Equal("mark", record.Parity);
        Assert.Equal("mark (not known here)", SerialForm.ParityTitle("mark"));
        Assert.Equal("RTS/CTS", SerialForm.FlowTitle("hardware"));
    }

    [Fact]
    public void ValidationAndLabels()
    {
        var form = new SerialForm();
        Assert.False(form.IsValid); // a port is needed
        form.Path = " /dev/cu.usbmodem101 ";
        Assert.True(form.IsValid);
        Assert.Equal("usbmodem101", form.ResolvedLabel);
        Assert.Equal("/dev/cu.usbmodem101", form.Settings.Path);
        form.BaudRate = 0;
        Assert.False(form.IsValid);
        form.BaudRate = 9600;
        form.DataBits = 9;
        Assert.False(form.IsValid);
        form.DataBits = 7;
        form.Label = "  Router console ";
        Assert.Equal("Router console", form.Record().Label);
        Assert.NotNull(form.Record().Tags);
    }

    [Fact]
    public void WindowsPortsWorkAsTheyAre()
    {
        var form = new SerialForm { Path = " COM3 " };
        Assert.True(form.IsValid);
        Assert.Equal("COM3", form.ResolvedLabel);
        Assert.Equal("COM3", form.Settings.Path);
        Assert.Equal("COM10", SerialPorts.ShortName(@"\\.\COM10"));
        Assert.Equal("usbserial-1410", SerialPorts.ShortName("/dev/cu.usbserial-1410"));
    }

    [Fact]
    public void ValidityIsAnnouncedWhenThePathChanges()
    {
        var form = new SerialForm();
        var changed = new List<string?>();
        form.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        form.Path = "COM1";
        Assert.Contains(nameof(SerialForm.IsValid), changed);
        Assert.Contains(nameof(SerialForm.ResolvedLabel), changed);
    }

    [Fact]
    public void BaudChoicesIncludeTheCurrentRate()
    {
        Assert.Equal([9600u, 74_880u, 115_200u], SerialForm.BaudChoices([9600, 115_200], 74_880));
        Assert.Equal(SerialForm.FallbackBaudRates, SerialForm.BaudChoices([], 9600));
        Assert.Contains(115_200u, NetkittyFfiMethods.CommonBaudRates()); // the core's list has the usual rates
    }

    [Fact]
    public void LineSummary()
    {
        var record = new SerialHostRecord(Id: null, Label: "x", Path: "COM1", BaudRate: 115_200);
        Assert.Equal("115200 8N1", record.LineSummary());
        record = record with { Parity = "even", DataBits = 7, StopBits = 2 };
        Assert.Equal("serial, 115200 7E2", record.Subtitle());
    }

    [Fact]
    public void PortNamesAreShortAndPlain()
    {
        Assert.Equal("usbserial-1410", Port("/dev/cu.usbserial-1410").Title());
        Assert.Equal("COM4", Port("COM4").Title());
        var named = Port("COM5", product: "FT232R\nUSB UART", manufacturer: "FTDI");
        Assert.Equal("FT232R USB UART", named.Title()); // a device's own name is kept to one line
        Assert.Equal("COM5 · FTDI · USB", named.Detail());
    }

    [Fact]
    public void PortListUsesItsListerAndShowsFailures()
    {
        Func<SerialPortRecord[]> result = () => [Port("COM10"), Port("COM3"), Port("COM1")];
        var list = new SerialPortList(() => result());
        list.Refresh();
        Assert.Equal(["COM1", "COM3", "COM10"], list.Ports.Select(p => p.Path));
        Assert.Null(list.Error);
        result = () => throw new CoreException.SerialFailed("no ports");
        list.Refresh();
        Assert.Empty(list.Ports);
        Assert.Equal("The serial port failed: no ports.", list.Error);
    }

    [Fact]
    public void TheCoreListsPortsWithoutOpeningAny()
    {
        var list = new SerialPortList();
        list.Refresh();
        Assert.True(list.Error is null || list.Ports.Count == 0);
    }
}
