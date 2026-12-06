using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Vault;

namespace NetKitty.App.Vaults;

/// Serial: pick a port and its settings, then connect, or save it to Hosts as a card of its own.
/// Listing ports opens nothing.
static class SerialDialog
{
    public static async void Show(VaultContext c, string? groupId, SerialHostRecord? existing)
    {
        var form = existing is null ? new SerialForm() : new SerialForm(existing);
        uint[] common;
        try { common = NetkittyFfiMethods.CommonBaudRates(); } catch (Exception) { common = []; }
        SerialPortRecord[] ports = [];
        string? listError = null;
        void ListPorts()
        {
            try
            {
                ports = NetkittyFfiMethods.ListSerialPorts();
                listError = null;
            }
            catch (Exception e)
            {
                ports = [];
                listError = ErrorText.Display(e);
            }
        }
        ListPorts();

        var body = new Border { MinWidth = 460 };
        var canConnect = VaultHooks.OpenSerialPort is not null || (existing is not null && VaultHooks.OpenSerial is not null);
        var dialog = Dialogs.Make(c.Root, existing is null ? "Serial" : "Edit Serial Connection", body,
            existing is null ? "Save to Hosts" : "Save");
        if (canConnect) dialog.SecondaryButtonText = "Connect";

        void Update()
        {
            dialog.IsPrimaryButtonEnabled = form.IsValid;
            dialog.IsSecondaryButtonEnabled = form.IsValid;
        }

        void Draw()
        {
            var portList = Nk.Column(2);
            foreach (var port in ports)
            {
                var selected = port.Path == form.Path;
                var row = new Button
                {
                    Content = Nk.Column(1, Nk.Text(SerialForm.Title(port)), Nk.Text(SerialForm.Detail(port), Nk.FontCaption, "NkTextSecondaryBrush")),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = selected ? Nk.B("NkBgSelectedBrush") : Nk.Transparent,
                    BorderBrush = selected ? Nk.B("NkAccentPrimaryBrush") : Nk.Transparent,
                    BorderThickness = Nk.T(1),
                    CornerRadius = new CornerRadius(Nk.RadiusMd),
                }.Id("serialPort");
                row.Click += (_, _) => { form = form with { Path = port.Path }; Draw(); };
                portList.Children.Add(row);
            }
            if (ports.Length == 0)
                portList.Children.Add(Nk.Caption(listError ?? "No serial ports found. Plug the device in, then Refresh."));
            var bauds = SerialForm.BaudChoices(common, form.BaudRate).Select(b => (b, b.ToString()));
            body.Child = new ScrollViewer
            {
                MaxHeight = 520,
                Content = Nk.Column(Nk.SpaceMd,
                    Nk.Caption("Connect to a device on a serial port, such as a router’s console."),
                    InspectorPanel.Section("Port",
                        Nk.Columns("*,auto", Nk.Text("Ports on this PC", Nk.FontCaption, "NkTextSecondaryBrush"),
                            Nk.Link("Refresh", () => { ListPorts(); Draw(); }, "serialRefresh")),
                        portList,
                        Fields.Text(Nk.GlyphUsb, "Device path, such as COM3", form.Path, v => { form = form with { Path = v }; Update(); }, "serialPath", "Device path")),
                    InspectorPanel.Section("Settings",
                        Fields.Picker(Nk.GlyphNumber, "Baud rate", (uint?)form.BaudRate, bauds.Select(b => ((uint?)b.b, b.Item2)), v => { if (v is { } rate) form = form with { BaudRate = rate }; Draw(); }, noneTitle: null, id: "serialBaud"),
                        Nk.Columns("*,*,*",
                            Fields.Picker(Nk.GlyphNumber, "Data bits", (byte?)form.DataBits, SerialForm.DataBitsChoices.Select(b => ((byte?)b, b.ToString())), v => { if (v is { } bits) form = form with { DataBits = bits }; Draw(); }, noneTitle: null, id: "serialDataBits"),
                            Fields.Picker(Nk.GlyphNumber, "Parity", form.Parity, ParityOptions(form.Parity), v => { if (v is not null) form = form with { Parity = v }; Draw(); }, noneTitle: null, id: "serialParity"),
                            Fields.Picker(Nk.GlyphNumber, "Stop bits", (byte?)form.StopBits, SerialForm.StopBitsChoices.Select(b => ((byte?)b, b.ToString())), v => { if (v is { } bits) form = form with { StopBits = bits }; Draw(); }, noneTitle: null, id: "serialStopBits")),
                        Fields.Picker(Nk.GlyphSync, "Flow control", form.FlowControl, SerialForm.FlowChoices.Select(p => (p.Value, p.Title)), v => { if (v is not null) form = form with { FlowControl = v }; Draw(); }, noneTitle: null, id: "serialFlow"),
                        Fields.Toggle(Nk.GlyphTerminal, "Local echo", form.LocalEcho, v => form = form with { LocalEcho = v }, "serialLocalEcho")),
                    InspectorPanel.Section("Label",
                        Fields.Text(Nk.GlyphTag, form.ResolvedLabel.Length == 0 ? "Label" : form.ResolvedLabel, form.Label, v => form = form with { Label = v }, "serialLabel", "Label"),
                        Nk.Caption("Used when you save it to Hosts.", "NkTextTertiaryBrush"))),
            };
            Update();
        }

        Draw();
        if (c.Root is null) return;
        var answer = await dialog.ShowAsync();
        if (answer == ContentDialogResult.None || !form.IsValid) return;
        if (answer == ContentDialogResult.Primary || existing is not null)
        {
            SerialHostRecord? saved = null;
            c.Run(() => saved = c.Vault.SerialHost(c.Vault.Save(form.Record(existing, groupId))));
            if (answer == ContentDialogResult.Secondary && saved is not null) VaultHooks.OpenSerial?.Invoke(saved);
            return;
        }
        VaultHooks.OpenSerialPort?.Invoke(form.Settings);
    }

    static List<(string, string)> ParityOptions(string current)
    {
        var list = SerialForm.ParityChoices.Select(p => (p.Value, p.Title)).ToList();
        if (list.All(p => p.Item1 != current)) list.Add((current, SerialForm.ParityTitle(current)));
        return list;
    }
}
