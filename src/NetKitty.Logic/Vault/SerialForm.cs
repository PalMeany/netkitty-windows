using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Vault;

/// The Serial dialog's settings, as typed. Values a newer version wrote for parity or flow
/// control are kept as they are. Opening a port is the terminal area's; this edits and saves.
public sealed record SerialForm
{
    public string Label { get; init; } = "";
    public string Path { get; init; } = "";
    public uint BaudRate { get; init; } = 9600;
    public byte DataBits { get; init; } = 8;
    public string Parity { get; init; } = "none";
    public byte StopBits { get; init; } = 1;
    public string FlowControl { get; init; } = "none";
    public bool LocalEcho { get; init; }

    public static readonly byte[] DataBitsChoices = [5, 6, 7, 8];
    public static readonly byte[] StopBitsChoices = [1, 2];
    public static readonly (string Value, string Title)[] ParityChoices = [("none", "None"), ("odd", "Odd"), ("even", "Even")];
    public static readonly (string Value, string Title)[] FlowChoices = [("none", "None"), ("software", "XON/XOFF"), ("hardware", "RTS/CTS")];
    /// What a picker offers when the core can't say.
    public static readonly uint[] FallbackBaudRates = [300, 1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200, 230400];

    public SerialForm() { }

    public SerialForm(SerialHostRecord record)
    {
        Label = record.Label;
        Path = record.Path;
        BaudRate = record.BaudRate;
        DataBits = record.DataBits;
        Parity = record.Parity;
        StopBits = record.StopBits;
        FlowControl = record.FlowControl;
        LocalEcho = record.LocalEcho;
    }

    public bool IsValid => Path.Trim().Length > 0 && BaudRate > 0 && DataBitsChoices.Contains(DataBits) && StopBitsChoices.Contains(StopBits);

    /// For opening the port without saving it.
    public SerialSettings Settings => new(Path.Trim(), BaudRate, DataBits, Parity, StopBits, FlowControl, LocalEcho);

    /// The label to save under: the one typed, else the device's short name.
    public string ResolvedLabel => Label.Trim().Length > 0 ? Label.Trim() : ShortName(Path.Trim());

    /// `existing` with these settings, so its group, tags, notes and anything a newer version
    /// wrote stay, or a new one.
    public SerialHostRecord Record(SerialHostRecord? existing = null, string? groupId = null) =>
        (existing ?? Drafts.Serial(groupId)) with
        {
            Label = ResolvedLabel,
            Path = Path.Trim(),
            BaudRate = BaudRate,
            DataBits = DataBits,
            Parity = Parity,
            StopBits = StopBits,
            FlowControl = FlowControl,
            LocalEcho = LocalEcho,
        };

    /// The baud rates to offer: the core's list, with the current rate if it is another.
    public static List<uint> BaudChoices(IReadOnlyCollection<uint> common, uint current)
    {
        var rates = (common.Count == 0 ? FallbackBaudRates : common).ToList();
        if (current > 0 && !rates.Contains(current)) rates.Add(current);
        rates.Sort();
        return rates;
    }

    public static string ParityTitle(string value) =>
        ParityChoices.FirstOrDefault(c => c.Value == value).Title ?? $"{value} (not known here)";

    public static string FlowTitle(string value) =>
        FlowChoices.FirstOrDefault(c => c.Value == value).Title ?? $"{value} (not known here)";

    /// `COM3` for `COM3`, `usbserial-1410` for `/dev/cu.usbserial-1410`, `COM3` for `\\.\COM3`.
    public static string ShortName(string path)
    {
        var name = path.Split('/', '\\').LastOrDefault(p => p.Length > 0) ?? path;
        return name.StartsWith("cu.", StringComparison.Ordinal) ? name[3..] : name;
    }

    /// What a port list row shows first: the product, else the device's short name.
    public static string Title(SerialPortRecord port) =>
        string.IsNullOrWhiteSpace(port.Product) ? ShortName(port.Path) : UntrustedText.SingleLine(port.Product, 60);

    /// The path, then who made it and its kind.
    public static string Detail(SerialPortRecord port)
    {
        var parts = new List<string> { port.Path };
        if (!string.IsNullOrWhiteSpace(port.Manufacturer)) parts.Add(UntrustedText.SingleLine(port.Manufacturer, 60));
        switch (port.Kind)
        {
            case SerialPortKind.Usb: parts.Add("USB"); break;
            case SerialPortKind.Bluetooth: parts.Add("Bluetooth"); break;
            case SerialPortKind.Pci: parts.Add("PCI"); break;
        }
        return string.Join(" · ", parts);
    }
}
