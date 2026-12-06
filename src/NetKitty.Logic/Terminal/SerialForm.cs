using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

/// A value a serial picker offers, and what it shows.
public sealed record SerialChoice(string Value, string Title);

/// The Serial sheet's settings, as typed. Values a newer version wrote for parity or flow
/// control are kept as they are. Call from the UI thread.
///
/// On Windows a port is `COM3` (or `\\.\COM10`), on the Mac `/dev/cu.usbserial-1410`:
/// nothing here reads the path beyond trimming it, so either works.
public sealed partial class SerialForm : ObservableObject
{
    public static readonly IReadOnlyList<byte> DataBitsChoices = [5, 6, 7, 8];
    public static readonly IReadOnlyList<byte> StopBitsChoices = [1, 2];
    public static readonly IReadOnlyList<SerialChoice> ParityChoices =
        [new("none", "None"), new("odd", "Odd"), new("even", "Even")];
    public static readonly IReadOnlyList<SerialChoice> FlowChoices =
        [new("none", "None"), new("software", "XON/XOFF"), new("hardware", "RTS/CTS")];
    /// What a picker offers when the core can't say.
    public static readonly IReadOnlyList<uint> FallbackBaudRates =
        [300, 1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200, 230400];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResolvedLabel))]
    private string label = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValid), nameof(ResolvedLabel))]
    private string path = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValid))]
    private uint baudRate = 9600;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValid))]
    private byte dataBits = 8;

    [ObservableProperty] private string parity = "none";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValid))]
    private byte stopBits = 1;

    [ObservableProperty] private string flowControl = "none";
    [ObservableProperty] private bool localEcho;

    public SerialForm() { }

    public SerialForm(SerialHostRecord record)
    {
        label = record.Label;
        path = record.Path;
        baudRate = record.BaudRate;
        dataBits = record.DataBits;
        parity = record.Parity;
        stopBits = record.StopBits;
        flowControl = record.FlowControl;
        localEcho = record.LocalEcho;
    }

    string TrimmedPath => TerminalText.TrimSpaces(Path);

    public bool IsValid =>
        TrimmedPath.Length > 0 && BaudRate > 0 && DataBitsChoices.Contains(DataBits) && StopBitsChoices.Contains(StopBits);

    /// For opening the port without saving it.
    public SerialSettings Settings =>
        new(TrimmedPath, BaudRate, DataBits, Parity, StopBits, FlowControl, LocalEcho);

    /// The label to save under: the one typed, else the device's short name.
    public string ResolvedLabel
    {
        get
        {
            var typed = TerminalText.TrimSpaces(Label);
            return typed.Length == 0 ? SerialPorts.ShortName(TrimmedPath) : typed;
        }
    }

    /// A record to save: `existing` with these settings, so its group, tags, notes and
    /// anything a newer version wrote stay, or a new one.
    public SerialHostRecord Record(SerialHostRecord? existing = null)
    {
        var record = existing ?? new SerialHostRecord(Id: null, Label: "", Path: "", Tags: []);
        return record with
        {
            Label = ResolvedLabel,
            Path = TrimmedPath,
            BaudRate = BaudRate,
            DataBits = DataBits,
            Parity = Parity,
            StopBits = StopBits,
            FlowControl = FlowControl,
            LocalEcho = LocalEcho,
        };
    }

    /// The baud rates to offer: the core's list (`NetkittyFfiMethods.CommonBaudRates()`),
    /// with the current rate if it is another.
    public static IReadOnlyList<uint> BaudChoices(IEnumerable<uint> common, uint current)
    {
        var rates = common.ToList();
        if (rates.Count == 0) rates = FallbackBaudRates.ToList();
        if (current > 0 && !rates.Contains(current)) rates.Add(current);
        rates.Sort();
        return rates;
    }

    public static string ParityTitle(string value) =>
        ParityChoices.FirstOrDefault(c => c.Value == value)?.Title ?? $"{value} (not known here)";

    public static string FlowTitle(string value) =>
        FlowChoices.FirstOrDefault(c => c.Value == value)?.Title ?? $"{value} (not known here)";
}

/// How saved serial connections and ports read.
public static class SerialPorts
{
    /// `usbserial-1410` for `/dev/cu.usbserial-1410`; `COM3` for `COM3` or `\\.\COM3`.
    public static string ShortName(string path)
    {
        var trimmed = path.TrimEnd('/', '\\');
        var name = trimmed[(trimmed.LastIndexOfAny(['/', '\\']) + 1)..];
        return name.StartsWith("cu.", StringComparison.Ordinal) ? name[3..] : name;
    }

    /// "115200 8N1", as serial settings are usually written.
    public static string LineSummary(this SerialHostRecord record)
    {
        var parity = record.Parity switch
        {
            "none" => "N",
            "odd" => "O",
            "even" => "E",
            _ => "?",
        };
        return $"{record.BaudRate} {record.DataBits}{parity}{record.StopBits}";
    }

    /// The card's second line.
    public static string Subtitle(this SerialHostRecord record) => $"serial, {record.LineSummary()}";

    /// What the list shows first: the product, else the device's short name.
    public static string Title(this SerialPortRecord port) =>
        port.Product is { } product && TerminalText.TrimSpaces(product).Length > 0
            ? UntrustedText.SingleLine(product, 60)
            : ShortName(port.Path);

    /// The path, then who made it and its kind.
    public static string Detail(this SerialPortRecord port)
    {
        var parts = new List<string> { port.Path };
        if (port.Manufacturer is { } maker && TerminalText.TrimSpaces(maker).Length > 0)
            parts.Add(UntrustedText.SingleLine(maker, 60));
        switch (port.Kind)
        {
            case SerialPortKind.Usb: parts.Add("USB"); break;
            case SerialPortKind.Bluetooth: parts.Add("Bluetooth"); break;
            case SerialPortKind.Pci: parts.Add("PCI"); break;
        }
        return string.Join(" · ", parts);
    }
}

/// The serial ports on this PC, for the sheet. Listing opens nothing. Call from the UI
/// thread.
public sealed class SerialPortList : ObservableObject
{
    readonly Func<SerialPortRecord[]> lister;
    IReadOnlyList<SerialPortRecord> ports = [];
    string? error;

    /// `lister` defaults to the core's `ListSerialPorts`.
    public SerialPortList(Func<SerialPortRecord[]>? lister = null) =>
        this.lister = lister ?? NetkittyFfiMethods.ListSerialPorts;

    /// By name, numbers by value: `COM3` before `COM10`.
    public IReadOnlyList<SerialPortRecord> Ports
    {
        get => ports;
        private set => SetProperty(ref ports, value);
    }

    public string? Error
    {
        get => error;
        private set => SetProperty(ref error, value);
    }

    public void Refresh()
    {
        try
        {
            var listed = lister().ToList();
            listed.Sort((a, b) => TerminalText.StandardCompare(a.Path, b.Path));
            Ports = listed;
            Error = null;
        }
        catch (Exception e)
        {
            Ports = [];
            Error = e.DisplayMessage();
        }
    }
}
