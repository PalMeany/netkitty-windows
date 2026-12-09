using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace NetKitty.App.Shell;

/// `NETKITTY_LIVE_MINIMIZED=1`: the mode live runs use on a PC someone else is using. Every
/// window opens minimized without taking activation, and the app never activates a window or
/// moves keyboard focus by itself. UI Automation patterns still reach everything. Without the
/// variable, windows open and focus as usual.
public static class LiveMode
{
    const int SwShowMinNoActive = 7;

    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    public static bool IsMinimized { get; } =
        Environment.GetEnvironmentVariable("NETKITTY_LIVE_MINIMIZED") == "1";

    /// `NETKITTY_LIVE_CAPTURE=<folder>`: live runs drive the app through files there, so that no
    /// input reaches the process (input from UI Automation lets Windows hand it the foreground).
    /// `<name>.req` holds one command, done in name order; `<name>.done` or `<name>.error.txt`
    /// answers it:
    /// - `capture [WIDTHxHEIGHT]`: the app renders its content itself, laid out at that size,
    ///   into `<name>.png`, so a minimized window that is never shown can still be looked at;
    /// - `invoke <AutomationId>`: clicks that button from inside;
    /// - `vault`: creates a local vault; `quick <target>`: quick-connects (`user@host:port`).
    public static string? CaptureFolder { get; } =
        Environment.GetEnvironmentVariable("NETKITTY_LIVE_CAPTURE") is { Length: > 0 } folder ? folder : null;

    /// Shows a window: activated normally, minimized and inactive in live mode.
    public static void Show(Window window)
    {
        if (CaptureFolder is { } folder && window is MainWindow) LiveCapture.Attach(window, folder);
        if (!IsMinimized)
        {
            window.Activate();
            return;
        }
        ShowWindow(WinRT.Interop.WindowNative.GetWindowHandle(window), SwShowMinNoActive);
    }

    /// Brings a window that is already open to the front, except in live mode.
    public static void Bring(Window? window)
    {
        if (window is not null && !IsMinimized) window.Activate();
    }

    /// Moves keyboard focus inside a window, except in live mode.
    public static void Focus(Control? control)
    {
        if (control is not null && !IsMinimized) control.Focus(FocusState.Programmatic);
    }
}

/// Runs the live run's file commands (see `LiveMode.CaptureFolder`).
static class LiveCapture
{
    public static void Attach(Window window, string folder)
    {
        Directory.CreateDirectory(folder);
        var busy = false;
        var timer = window.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(300);
        timer.Tick += async (_, _) =>
        {
            if (busy) return;
            var request = Directory.EnumerateFiles(folder, "*.req").Order(StringComparer.Ordinal).FirstOrDefault();
            if (request is null) return;
            busy = true;
            var name = Path.GetFileNameWithoutExtension(request);
            try
            {
                var command = File.ReadAllText(request).Trim();
                File.Delete(request);
                await Run(window, folder, name, command);
                File.WriteAllText(Path.Combine(folder, name + ".done"), command);
            }
            catch (Exception e)
            {
                try { File.WriteAllText(Path.Combine(folder, name + ".error.txt"), e.ToString()); } catch (Exception) { }
            }
            finally { busy = false; }
        };
        timer.Start();
        window.Closed += (_, _) => timer.Stop();
    }

    static async Task Run(Window window, string folder, string name, string command)
    {
        var space = command.IndexOf(' ');
        var verb = space < 0 ? command : command[..space];
        var argument = space < 0 ? "" : command[(space + 1)..].Trim();
        switch (verb)
        {
            case "capture":
                await Capture(window, Path.Combine(folder, name + ".png"), argument);
                break;
            case "invoke":
                var element = Find(window.Content, argument) ?? throw new InvalidOperationException($"no element '{argument}'");
                if (element is not Button button) throw new InvalidOperationException($"'{argument}' is a {element.GetType().Name}");
                new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(button).Invoke();
                break;
            case "vault":
                await App.Model.CreateLocalVault();
                break;
            case "quick":
                var target = NetKitty.Logic.Vault.QuickConnectTarget.Parse(argument) ?? throw new InvalidOperationException($"not a target: {argument}");
                if (App.Model.QuickConnect(target) is { } problem) throw new InvalidOperationException(problem);
                break;
            default:
                throw new InvalidOperationException($"unknown command '{command}'");
        }
    }

    static FrameworkElement? Find(DependencyObject? root, string id)
    {
        if (root is null) return null;
        if (root is FrameworkElement { Visibility: Visibility.Visible } element
            && Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(element) == id) return element;
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
            if (Find(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i), id) is { } found) return found;
        return null;
    }

    static async Task Capture(Window window, string path, string size)
    {
        if (window.Content is not FrameworkElement root) throw new InvalidOperationException("no content");
        var parts = size.Split('x', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        double width = 0, height = 0;
        var sized = parts.Length == 2 && double.TryParse(parts[0], out width) && double.TryParse(parts[1], out height);
        if (sized)
        {
            root.Width = width;
            root.Height = height;
            root.HorizontalAlignment = HorizontalAlignment.Left;
            root.VerticalAlignment = VerticalAlignment.Top;
            root.UpdateLayout();
            await Task.Delay(700); // let animations settle
        }
        try
        {
            var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
            await bitmap.RenderAsync(root);
            var pixels = await bitmap.GetPixelsAsync();
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
            var scale = root.XamlRoot?.RasterizationScale ?? 1;
            encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
                (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96 * scale, 96 * scale,
                System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.ToArray(pixels));
            await encoder.FlushAsync();
            stream.Seek(0);
            var bytes = new byte[stream.Size];
            using (var reader = new Windows.Storage.Streams.DataReader(stream))
            {
                await reader.LoadAsync((uint)stream.Size);
                reader.ReadBytes(bytes);
            }
            await File.WriteAllBytesAsync(path, bytes);
        }
        finally
        {
            if (sized)
            {
                root.Width = double.NaN;
                root.Height = double.NaN;
                root.HorizontalAlignment = HorizontalAlignment.Stretch;
                root.VerticalAlignment = VerticalAlignment.Stretch;
            }
        }
    }
}
