using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using NetKitty.Logic.App;

namespace NetKitty.App.Shell;

/// Feeds `AutoLock` what only Windows sees: input in the window, the idle tick, the session
/// locking (Win+L) and the PC going to sleep. As `AutoLockMonitor` on the Mac.
///
/// Input inside a WebView2 (the terminal) doesn't reach XAML: the terminal view calls
/// `AutoLock.MarkActive()` itself.
public sealed class AutoLockMonitor : IDisposable
{
    const int WmPowerBroadcast = 0x0218;
    const int PbtApmSuspend = 0x0004;
    const int WmWtsSessionChange = 0x02B1;
    const int WtsSessionLock = 0x7;
    const int NotifyForThisSession = 0;

    delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);

    [DllImport("comctl32.dll")]
    static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id, UIntPtr data);
    [DllImport("comctl32.dll")]
    static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id);
    [DllImport("comctl32.dll")]
    static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("wtsapi32.dll")]
    static extern bool WTSRegisterSessionNotification(IntPtr hWnd, int flags);
    [DllImport("wtsapi32.dll")]
    static extern bool WTSUnRegisterSessionNotification(IntPtr hWnd);

    readonly AutoLock autoLock;
    readonly DispatcherQueueTimer timer;
    readonly IntPtr hwnd;
    readonly SubclassProc proc; // kept alive for as long as the subclass is installed
    DateTimeOffset lastMark;

    public AutoLockMonitor(MainWindow window, AutoLock autoLock)
    {
        this.autoLock = autoLock;
        timer = window.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(15);
        timer.Tick += (_, _) => autoLock.Tick();
        timer.Start();

        var root = window.RootElement;
        root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, _) => Mark()), true);
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => Mark()), true);
        root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, _) => Mark()), true);

        hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        proc = WindowProc;
        try
        {
            SetWindowSubclass(hwnd, proc, 1, 0);
            WTSRegisterSessionNotification(hwnd, NotifyForThisSession);
        }
        catch
        {
            // Without these only the idle timer locks; nothing else depends on them.
        }
    }

    /// Pointer moves come many times a second; a mark every few seconds is plenty.
    void Mark()
    {
        var now = DateTimeOffset.Now;
        if (now - lastMark < TimeSpan.FromSeconds(2)) return;
        lastMark = now;
        autoLock.MarkActive(now);
    }

    IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
    {
        if ((msg == WmWtsSessionChange && (int)wParam == WtsSessionLock)
            || (msg == WmPowerBroadcast && (int)wParam == PbtApmSuspend))
        {
            autoLock.MachineWentAway();
        }
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        timer.Stop();
        try
        {
            WTSUnRegisterSessionNotification(hwnd);
            RemoveWindowSubclass(hwnd, proc, 1);
        }
        catch { }
    }
}
