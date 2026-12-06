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

    /// Shows a window: activated normally, minimized and inactive in live mode.
    public static void Show(Window window)
    {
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
