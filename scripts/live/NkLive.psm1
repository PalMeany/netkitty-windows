<#
  NkLive: drives NetKitty on the PC for live runs. Windows PowerShell 5.1.

  The PC is the owner's gaming PC. A live run must never take focus or show anything:
  - NetKitty starts minimized and not activated: CreateProcess with STARTF_USESHOWWINDOW
    and SW_SHOWMINNOACTIVE, plus NETKITTY_LIVE_MINIMIZED=1, the app's own no-activate start.
  - Nothing here may activate, restore, focus or bring a window forward. There is no
    SetForegroundWindow, no SetFocus, no restore, no Activate, and no keyboard or mouse
    input. The only ShowWindow call minimizes without activation (SW_SHOWMINNOACTIVE),
    as a safety net if a build ignores the minimized start.
    tests/NetKitty.Tests/Platform/LiveScriptsTests.cs enforces this.
  - The window is driven through UI Automation patterns only: Invoke, Toggle,
    SelectionItem, ExpandCollapse, Value.
  - Screenshots are PrintWindow(PW_RENDERFULLCONTENT) of the minimized window. When that
    comes back blank, the shot is skipped with a note («нужен прогон без игры»); the
    window is never restored to capture it.
  - A foreground guard records the foreground process before, during and after the run.

  Everything here must run in the interactive desktop session (run-interactive.ps1 runs
  it hidden, through a scheduled task, wscript and conhost --headless).
#>
Set-StrictMode -Version 2
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing

if (-not ('NkLive.Native' -as [type])) {
    Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
namespace NkLive {
public static class Native {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct WINDOWPLACEMENT {
        public int length, flags, showCmd; public POINT minPos, maxPos; public RECT normal; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct STARTUPINFO {
        public int cb; public string lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError; }
    [StructLayout(LayoutKind.Sequential)] struct PROCESS_INFORMATION {
        public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcess(string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit,
        uint flags, IntPtr env, string cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT wp);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] static extern IntPtr SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    const uint PW_RENDERFULLCONTENT = 2;
    const int STARTF_USESHOWWINDOW = 1;
    const short SW_SHOWMINNOACTIVE = 7;

    // Physical pixels for window rects and captures.
    public static void DpiAware() { SetProcessDpiAwarenessContext(new IntPtr(-4)); }
    public static uint Dpi(IntPtr hwnd) { return GetDpiForWindow(hwnd); }
    public static bool Alive(IntPtr hwnd) { return IsWindow(hwnd); }
    public static bool Minimized(IntPtr hwnd) { return IsIconic(hwnd); }

    // Starts exe minimized and not activated: STARTF_USESHOWWINDOW + SW_SHOWMINNOACTIVE.
    // The environment is this process's. Returns the pid.
    public static int LaunchMinimizedNoActivate(string exe, string cwd) {
        var si = new STARTUPINFO();
        si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
        si.dwFlags = STARTF_USESHOWWINDOW;
        si.wShowWindow = SW_SHOWMINNOACTIVE;
        PROCESS_INFORMATION pi;
        var cmd = new StringBuilder("\"" + exe + "\"");
        if (!CreateProcess(exe, cmd, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, cwd, ref si, out pi))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        return pi.dwProcessId;
    }

    // Our UI Automation actions. An Invoke registers as input with Windows (GetLastInputInfo),
    // so NkLiveNormal's owner watch must know which input was ours.
    public static volatile bool InAction;
    public static uint LastAction;
    public static void BeginAction() { InAction = true; }
    public static void EndAction() { LastAction = (uint)Environment.TickCount; InAction = false; }

    // Safety net only: minimizes without activating. Never restores.
    public static void MinimizeNoActivate(IntPtr hwnd) { ShowWindowAsync(hwnd, SW_SHOWMINNOACTIVE); }

    // PrintWindow of the window as it is, minimized included, sized from its normal
    // placement. Returns null on success, "blank" when nothing was drawn, or an error.
    public static string Capture(IntPtr hwnd, string path) {
        if (!IsWindow(hwnd)) return "no such window";
        var wp = new WINDOWPLACEMENT();
        wp.length = Marshal.SizeOf(typeof(WINDOWPLACEMENT));
        if (!GetWindowPlacement(hwnd, ref wp)) return "GetWindowPlacement failed";
        int w = wp.normal.Right - wp.normal.Left, h = wp.normal.Bottom - wp.normal.Top;
        RECT now;
        // A shown window (normal mode) is captured at its real size, maximized included.
        if (!IsIconic(hwnd) && GetWindowRect(hwnd, out now)) { w = now.Right - now.Left; h = now.Bottom - now.Top; }
        if (w <= 0 || h <= 0) return "the window has no size";
        using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb)) {
            using (var g = Graphics.FromImage(bmp)) {
                IntPtr hdc = g.GetHdc();
                bool ok;
                try { ok = PrintWindow(hwnd, hdc, PW_RENDERFULLCONTENT); }
                finally { g.ReleaseHdc(hdc); }
                if (!ok) return "PrintWindow failed";
            }
            // A minimized window prints only its iconic caption stub (about 160x28 at
            // 96 dpi) in the top-left corner; the rest stays empty. Measured on the PC.
            int skip = IsIconic(hwnd) ? (int)(GetDpiForWindow(hwnd) * 4.2) : 0;
            if (Uniform(bmp, skip, skip / 5)) return "blank";
            bmp.Save(path, ImageFormat.Png);
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct CREDENTIAL {
        public uint Flags; public uint Type; public IntPtr TargetName; public IntPtr Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize; public IntPtr CredentialBlob; public uint Persist;
        public uint AttributeCount; public IntPtr Attributes; public IntPtr TargetAlias; public IntPtr UserName;
    }
    [DllImport("advapi32.dll", EntryPoint = "CredEnumerateW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredEnumerate(string filter, uint flags, out uint count, out IntPtr credentials);
    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredDelete(string target, uint type, uint flags);
    [DllImport("advapi32.dll")] static extern void CredFree(IntPtr buffer);

    // Deletes the generic credentials under "<ns>/"; returns how many went.
    public static int DeleteCredentials(string ns) {
        uint count; IntPtr list;
        if (!CredEnumerate(ns + "/*", 0, out count, out list)) return 0;
        var targets = new System.Collections.Generic.List<string>();
        try {
            for (int i = 0; i < count; i++) {
                IntPtr item = Marshal.ReadIntPtr(list, i * IntPtr.Size);
                var c = (CREDENTIAL)Marshal.PtrToStructure(item, typeof(CREDENTIAL));
                if (c.Type == 1) targets.Add(Marshal.PtrToStringUni(c.TargetName));
            }
        } finally { CredFree(list); }
        int n = 0;
        foreach (var t in targets) if (CredDelete(t, 1, 0)) n++;
        return n;
    }

    // True when a grid of samples outside the top-left skipW x skipH corner is all one
    // colour: nothing was rendered there.
    public static bool Uniform(Bitmap bmp, int skipW, int skipH) {
        int first = bmp.GetPixel(bmp.Width - 1, bmp.Height - 1).ToArgb();
        for (int y = 0; y < bmp.Height; y += Math.Max(1, bmp.Height / 40))
            for (int x = 0; x < bmp.Width; x += Math.Max(1, bmp.Width / 40))
                if (!(x < skipW && y < skipH) && bmp.GetPixel(x, y).ToArgb() != first) return false;
        return true;
    }
}

// Who has the foreground: the process name, and whether its window covers its monitor.
// Window titles are not read: they are the owner's.
public static class Guard {
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public Native.RECT rcMonitor, rcWork; public int dwFlags; }
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Native.RECT rect);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    public static string Foreground() {
        IntPtr h = GetForegroundWindow();
        if (h == IntPtr.Zero) return "(none)";
        uint pid; GetWindowThreadProcessId(h, out pid);
        string name;
        try { name = Process.GetProcessById((int)pid).ProcessName; } catch { name = "?"; }
        return name + " pid " + pid + (Fullscreen(h) ? " fullscreen" : "");
    }

    public static uint ForegroundPid() {
        uint pid = 0; IntPtr h = GetForegroundWindow();
        if (h != IntPtr.Zero) GetWindowThreadProcessId(h, out pid);
        return pid;
    }

    static bool Fullscreen(IntPtr h) {
        Native.RECT r;
        if (!GetWindowRect(h, out r)) return false;
        var mi = new MONITORINFO(); mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
        if (!GetMonitorInfo(MonitorFromWindow(h, 2), ref mi)) return false;
        return r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top &&
               r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
    }

    static Timer timer;
    static readonly List<string> seen = new List<string>();
    static string last;

    // Samples the foreground every intervalMs, keeping each change.
    public static void Start(int intervalMs) {
        lock (seen) { seen.Clear(); last = null; }
        timer = new Timer(_ => Sample(), null, 0, intervalMs);
    }

    static void Sample() {
        string now = Foreground();
        lock (seen) { if (now != last) { seen.Add(DateTime.Now.ToString("HH:mm:ss.fff") + " " + now); last = now; } }
    }

    public static string[] Stop() {
        if (timer != null) { timer.Dispose(); timer = null; }
        Sample();
        lock (seen) { return seen.ToArray(); }
    }
}
}
'@
}
[NkLive.Native]::DpiAware()

$script:Process = $null
$script:Window = $null
$script:Hwnd = [IntPtr]::Zero
$script:MainHwnd = [IntPtr]::Zero
$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]

# Note for a skipped shot, in Russian as the reports are.
$script:NeedsRunWithoutGame = 'нужен прогон без игры'

function Write-NkLog([string]$Message) {
    $line = "[{0}] {1}" -f (Get-Date -Format 'HH:mm:ss.fff'), $Message
    Write-Host $line
}

<# The process that has the foreground now: "name pid N [fullscreen]". #>
function Get-NkForeground { return [NkLive.Guard]::Foreground() }

function Start-NkForegroundWatch([int]$IntervalMs = 100) { [NkLive.Guard]::Start($IntervalMs) }
function Stop-NkForegroundWatch { return [NkLive.Guard]::Stop() }

<# Starts NetKitty minimized and not activated, with its own data folder, and waits for
   its (minimized) main window. #>
function Start-NetKitty {
    param(
        [Parameter(Mandatory)] [string]$Exe,
        [Parameter(Mandatory)] [string]$DataDir,
        [int]$TimeoutSec = 60,
        [switch]$Fresh
    )
    if (-not (Test-Path $Exe)) { throw "no NetKitty at $Exe" }
    if ($Fresh -and (Test-Path $DataDir)) { Remove-Item -Recurse -Force $DataDir }
    New-Item -ItemType Directory -Force $DataDir | Out-Null
    $env:NETKITTY_DATA_DIR = $DataDir
    $env:NETKITTY_LIVE_MINIMIZED = '1'
    $id = [NkLive.Native]::LaunchMinimizedNoActivate($Exe, (Split-Path -Parent $Exe))
    Write-NkLog "started NetKitty pid $id minimized, not activated; data $DataDir"
    return Register-NkProcess -Process ([System.Diagnostics.Process]::GetProcessById($id)) -TimeoutSec $TimeoutSec
}

<# Waits for the main window of a NetKitty process this run started and drives it from now
   on. Without -Visible (NkLiveNormal's normal mode only) a window that came up is put back
   down without activation. #>
function Register-NkProcess {
    param([Parameter(Mandatory)] [System.Diagnostics.Process]$Process, [int]$TimeoutSec = 60, [switch]$Visible)
    $script:Process = $Process
    $id = $Process.Id
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while ((Get-Date) -lt $deadline) {
        if ($script:Process.HasExited) { throw "NetKitty exited with code $($script:Process.ExitCode)" }
        $script:Process.Refresh()
        $h = $script:Process.MainWindowHandle
        if ($h -ne [IntPtr]::Zero) {
            $script:Hwnd = $h
            $script:MainHwnd = $h
            if (-not $Visible -and -not [NkLive.Native]::Minimized($h)) {
                # A build without NETKITTY_LIVE_MINIMIZED showed itself; put it back down,
                # without activating anything.
                [NkLive.Native]::MinimizeNoActivate($h)
                Write-NkLog 'WARNING: the window was not minimized; minimized it (no activation). The build lacks NETKITTY_LIVE_MINIMIZED?'
            }
            $script:Window = $AE::FromHandle($h)
            Write-NkLog "window 0x$($h.ToString('X')) pid $id minimized=$([NkLive.Native]::Minimized($h)) dpi $([NkLive.Native]::Dpi($h))"
            return $script:Process
        }
        Start-Sleep -Milliseconds 250
    }
    throw "NetKitty showed no window in $TimeoutSec s"
}

function Get-NkHwnd { return $script:Hwnd }

<# Drives another top-level window of the NetKitty process (the Settings window, a dialog),
   found by its UIA name, AutomationId or window class; -Main goes back to the main window. #>
function Select-NkTopWindow {
    param([string]$Name, [switch]$Main, [int]$TimeoutSec = 10)
    if (-not $script:Process) { throw 'NetKitty is not running' }
    if ($Main) {
        $script:Hwnd = $script:MainHwnd
        $script:Window = $AE::FromHandle($script:MainHwnd)
        return $script:Window
    }
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $script:Process.Id)
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    do {
        # Owned windows (a file dialog) may sit under the main window instead of the desktop.
        $candidates = @($AE::RootElement.FindAll($TS::Children, $cond)) + @($AE::FromHandle($script:MainHwnd).FindAll($TS::Children, $cond))
        foreach ($w in $candidates) {
            if ($w.Current.Name -eq $Name -or $w.Current.AutomationId -eq $Name -or $w.Current.ClassName -eq $Name) {
                $script:Window = $w
                $script:Hwnd = [IntPtr]$w.Current.NativeWindowHandle
                return $w
            }
        }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    throw "no NetKitty window '$Name'"
}

function Get-NkWindow {
    if (-not $script:Window) { throw 'NetKitty is not running; call Start-NetKitty' }
    return $script:Window
}

<# Finds an element by AutomationId under the main window, waiting for it to appear. #>
function Find-NkElement {
    param([Parameter(Mandatory)] [string]$Id, [int]$TimeoutSec = 10, [switch]$Optional)
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::AutomationIdProperty, $Id)
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    do {
        $found = (Get-NkWindow).FindFirst($TS::Descendants, $cond)
        if (-not $found) { $found = Find-NkInControlView $Id }
        if ($found) { return $found }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    if ($Optional) { return $null }
    throw "no element with AutomationId '$Id'"
}

<# FindFirst missed elements next to a WebView2 being created (the host-key prompt) that the
   control view walk sees: walk it as a fallback. #>
function Find-NkInControlView([string]$Id, [int]$Depth = 40) {
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $stack = New-Object System.Collections.Stack
    $stack.Push(@((Get-NkWindow), 0))
    while ($stack.Count -gt 0) {
        $item = $stack.Pop(); $el = $item[0]; $level = $item[1]
        try { if ($el.Current.AutomationId -eq $Id) { return $el } } catch { continue }
        if ($level -ge $Depth) { continue }
        try { $child = $walker.GetFirstChild($el) } catch { $child = $null }
        while ($child) {
            $stack.Push(@($child, ($level + 1)))
            try { $child = $walker.GetNextSibling($child) } catch { $child = $null }
        }
    }
    return $null
}

function Find-NkElementByName {
    param([Parameter(Mandatory)] [string]$Name, [int]$TimeoutSec = 10)
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $Name)
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    do {
        $found = (Get-NkWindow).FindFirst($TS::Descendants, $cond)
        if ($found) { return $found }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    throw "no element named '$Name'"
}

function Get-NkPattern($Element, $Pattern) {
    $p = $null
    if ($Element.TryGetCurrentPattern($Pattern, [ref]$p)) { return $p }
    return $null
}

<# Runs a UIA action (a pattern call) marked as ours, for the owner watch in normal mode. #>
function Use-NkUia([Parameter(Mandatory)] [scriptblock]$Action) {
    [NkLive.Native]::BeginAction()
    try { & $Action } finally { [NkLive.Native]::EndAction() }
}

<# Operates an element through a UIA pattern: Invoke, else Toggle, SelectionItem or
   ExpandCollapse. Never focuses it. #>
function Invoke-NkElement {
    param([Parameter(Mandatory)] [string]$Id, [int]$TimeoutSec = 10)
    $e = Find-NkElement -Id $Id -TimeoutSec $TimeoutSec
    $p = Get-NkPattern $e ([System.Windows.Automation.InvokePattern]::Pattern)
    if ($p) { Use-NkUia { $p.Invoke() }; Write-NkLog "invoke $Id"; return }
    $p = Get-NkPattern $e ([System.Windows.Automation.TogglePattern]::Pattern)
    if ($p) { Use-NkUia { $p.Toggle() }; Write-NkLog "toggle $Id"; return }
    $p = Get-NkPattern $e ([System.Windows.Automation.SelectionItemPattern]::Pattern)
    if ($p) { Use-NkUia { $p.Select() }; Write-NkLog "select $Id"; return }
    $p = Get-NkPattern $e ([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    if ($p) { Use-NkUia { $p.Expand() }; Write-NkLog "expand $Id"; return }
    throw "'$Id' supports no Invoke, Toggle, SelectionItem or ExpandCollapse pattern"
}

<# Sets a text field through ValuePattern. -Secret keeps the value out of the log. #>
function Set-NkValue {
    param([Parameter(Mandatory)] [string]$Id, [Parameter(Mandatory)] [AllowEmptyString()] [string]$Value,
        [switch]$Secret, [int]$TimeoutSec = 10)
    $e = Find-NkElement -Id $Id -TimeoutSec $TimeoutSec
    $p = Get-NkPattern $e ([System.Windows.Automation.ValuePattern]::Pattern)
    if (-not $p) { throw "'$Id' has no ValuePattern" }
    Use-NkUia { $p.SetValue($Value) }
    Write-NkLog ("set $Id = " + $(if ($Secret) { '(hidden)' } else { "'$Value'" }))
}

function Get-NkValue {
    param([Parameter(Mandatory)] [string]$Id, [int]$TimeoutSec = 10)
    $e = Find-NkElement -Id $Id -TimeoutSec $TimeoutSec
    $p = Get-NkPattern $e ([System.Windows.Automation.ValuePattern]::Pattern)
    if ($p) { return $p.Current.Value }
    return $e.Current.Name
}

<# Waits until an element with this AutomationId exists (or, with -Gone, no longer does). #>
function Wait-NkElement {
    param([Parameter(Mandatory)] [string]$Id, [int]$TimeoutSec = 15, [switch]$Gone)
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    do {
        $e = Find-NkElement -Id $Id -TimeoutSec 0 -Optional
        if ($Gone -and -not $e) { return }
        if (-not $Gone -and $e) { return $e }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    throw ("timed out waiting for '$Id'" + $(if ($Gone) { ' to go' } else { '' }))
}

<# Lists the UI Automation tree under the window (control view): type, name, AutomationId, patterns. #>
function Get-NkTree {
    param([int]$Depth = 12, [string]$Path)
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $lines = New-Object System.Collections.Generic.List[string]
    function Walk($el, [int]$level) {
        if ($level -gt $Depth) { return }
        $c = $el.Current
        $pats = ($el.GetSupportedPatterns() | Where-Object { $_ } | ForEach-Object { "$($_.ProgrammaticName)" -replace 'PatternIdentifiers.Pattern', '' }) -join ','
        $type = if ($c.ControlType) { "$($c.ControlType.ProgrammaticName)" -replace 'ControlType.', '' } else { '?' }
        $lines.Add(('{0}{1} "{2}" [{3}] {{{4}}}{5}' -f ('  ' * $level), $type, $c.Name, $c.AutomationId, $pats,
                $(if ($c.IsOffscreen) { ' offscreen' } else { '' })))
        $child = $walker.GetFirstChild($el)
        while ($child) { Walk $child ($level + 1); $child = $walker.GetNextSibling($child) }
    }
    Walk (Get-NkWindow) 0
    if ($Path) { $lines | Set-Content -Path $Path -Encoding UTF8; Write-NkLog "tree -> $Path ($($lines.Count) elements)" }
    return $lines
}

<# Captures the minimized NetKitty window with PrintWindow, never restoring it. When the
   capture is blank, writes <name>.skipped.txt with the note instead and returns
   'skipped'; otherwise 'saved'. #>
function Save-NkWindowPng {
    param([Parameter(Mandatory)] [string]$Path, [int]$SettleMs = 300)
    if (-not $script:Process) { throw 'NetKitty is not running' }
    Start-Sleep -Milliseconds $SettleMs
    $err = [NkLive.Native]::Capture($script:Hwnd, $Path)
    if (-not $err) { Write-NkLog "shot -> $Path"; return 'saved' }
    $note = [IO.Path]::ChangeExtension($Path, '.skipped.txt')
    $text = "screenshot skipped: PrintWindow of the minimized window gave $err. $script:NeedsRunWithoutGame"
    [IO.File]::WriteAllText($note, $text, (New-Object Text.UTF8Encoding($true)))
    Write-NkLog "shot skipped ($err) -> $note"
    return 'skipped'
}

<# Closes NetKitty: WM_CLOSE to its window (activates nothing), then ends the process if
   it lingers. #>
function Stop-NetKitty {
    param([int]$TimeoutSec = 10)
    if (-not $script:Process) { return }
    if (-not $script:Process.HasExited) {
        [void]$script:Process.CloseMainWindow()
        if (-not $script:Process.WaitForExit($TimeoutSec * 1000)) {
            Write-NkLog 'NetKitty did not close; ending it'
            $script:Process.Kill()
            [void]$script:Process.WaitForExit(5000)
        }
    }
    $exit = try { $script:Process.ExitCode } catch { '?' }
    Write-NkLog "NetKitty exited ($exit)"
    $script:Process = $null
    $script:Window = $null
    $script:Hwnd = [IntPtr]::Zero
}

<# The credential namespace the app uses for this data folder (WindowsSecretStore.NamespaceFor). #>
function Get-NkSecretNamespace([Parameter(Mandatory)] [string]$DataDir) {
    $full = [IO.Path]::GetFullPath($DataDir)
    if ($full.Length -gt 3) { $full = $full.TrimEnd('\', '/') }
    $sha = [Security.Cryptography.SHA256]::Create()
    $hash = -join ($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($full.ToLowerInvariant())) | ForEach-Object { $_.ToString('x2') })
    return 'NetKitty-' + $hash.Substring(0, 12)
}

<# Removes what a live run left in Credential Manager for its isolated data folder. Never
   touches the real app's `NetKitty/` credentials. #>
function Clear-NkSecrets([Parameter(Mandatory)] [string]$DataDir) {
    $real = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'NetKitty')).TrimEnd('\').ToLowerInvariant()
    if ([IO.Path]::GetFullPath($DataDir).TrimEnd('\', '/').ToLowerInvariant() -eq $real) {
        throw 'refusing to clear the real NetKitty credentials'
    }
    $ns = Get-NkSecretNamespace $DataDir
    $n = [NkLive.Native]::DeleteCredentials($ns)
    Write-NkLog "cleared $n credential(s) under $ns/"
}

Export-ModuleMember -Function Use-NkUia, Write-NkLog, Get-NkForeground, Start-NkForegroundWatch, Stop-NkForegroundWatch,
    Start-NetKitty, Register-NkProcess, Get-NkHwnd, Select-NkTopWindow, Get-NkWindow, Find-NkElement, Find-NkElementByName, Invoke-NkElement, Set-NkValue,
    Get-NkValue, Wait-NkElement, Get-NkTree, Save-NkWindowPng, Stop-NetKitty, Get-NkSecretNamespace, Clear-NkSecrets
