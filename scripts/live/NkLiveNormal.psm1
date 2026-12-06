<#
  NkLiveNormal: live runs with a normal, visible, focused NetKitty window. Windows
  PowerShell 5.1. Import it after NkLive.psm1.

  Only with the owner's permission. It refuses to load unless NK_LIVE_NORMAL=1, which
  run-interactive.ps1 sets only when it is given -Normal (run-live.sh: NK_LIVE_NORMAL=1).
  NkLive.psm1 itself stays minimized-only.

  What it may do, and the guards on each:
  - Start NetKitty maximized (CreateProcess, STARTF_USESHOWWINDOW + SW_SHOWMAXIMIZED),
    without NETKITTY_LIVE_MINIMIZED.
  - Bring NetKitty's own window to the front (SetForegroundWindow). The window must belong
    to the NetKitty process; any other window is refused.
  - Send keys and text (SendInput), only while a NetKitty window has the foreground. That is
    checked right before every send, and the send is refused otherwise.
  - Watch for a game every 250 ms: a known game or anti-cheat process (faceit, cs2, aces,
    dota2, valorant, ...) or a fullscreen foreground window that is not ours. On the first
    sign it minimizes NetKitty's own windows (SW_MINIMIZE, our process only), and from then
    on every step and every send refuses. Steam alone is fine.
  - Watch for the owner: NetKitty starts only after 15 s without input (GetLastInputInfo:
    only the time of the last input, never what it was), so a new window can't catch him
    mid-sentence. Input that is not ours while NetKitty is in front means his keys would
    land here: our windows are minimized and the run stops (exit 7). While another app is in
    front, the run goes on behind it with UI Automation only, and key steps are skipped.
  Other applications' windows are never touched: windows are enumerated only to find the
  ones that belong to our process.
#>
Set-StrictMode -Version 2
if ($env:NK_LIVE_NORMAL -ne '1') {
    throw 'NkLiveNormal needs NK_LIVE_NORMAL=1: a visible run happens only with the owner''s permission (run-interactive.ps1 -Normal)'
}
if (-not (Get-Command Register-NkProcess -ErrorAction SilentlyContinue)) {
    throw 'import NkLive.psm1 before NkLiveNormal.psm1'
}

if (-not ('NkLive.Normal' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
namespace NkLive {
public static class Normal {
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct STARTUPINFO {
        public int cb; public string lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError; }
    [StructLayout(LayoutKind.Sequential)] struct PROCESS_INFORMATION {
        public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public int dwFlags; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)] struct INPUTUNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public INPUTUNION u; }
    [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize, dwTime; }
    delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcess(string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit,
        uint flags, IntPtr env, string cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

    const int STARTF_USESHOWWINDOW = 1;
    const short SW_SHOWMAXIMIZED = 3;
    const int SW_MINIMIZE = 6;
    const uint INPUT_KEYBOARD = 1, KEYEVENTF_KEYUP = 2, KEYEVENTF_UNICODE = 4, KEYEVENTF_EXTENDEDKEY = 1;

    // The NetKitty process this run started. Only its windows are ever shown, minimized,
    // brought forward or typed into.
    public static int OurPid;

    public static int LaunchMaximized(string exe, string cwd) {
        var si = new STARTUPINFO();
        si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
        si.dwFlags = STARTF_USESHOWWINDOW;
        si.wShowWindow = SW_SHOWMAXIMIZED;
        PROCESS_INFORMATION pi;
        var cmd = new StringBuilder("\"" + exe + "\"");
        if (!CreateProcess(exe, cmd, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, cwd, ref si, out pi))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        OurPid = pi.dwProcessId;
        return pi.dwProcessId;
    }

    static bool IsOurs(IntPtr hwnd) {
        if (hwnd == IntPtr.Zero || OurPid == 0) return false;
        uint pid; GetWindowThreadProcessId(hwnd, out pid);
        return pid == (uint)OurPid;
    }

    // A NetKitty window has the foreground.
    public static bool OursInFront() { return IsOurs(GetForegroundWindow()); }

    // The visible top-level windows of our process; other processes' windows are skipped.
    public static List<IntPtr> OurWindows() {
        var list = new List<IntPtr>();
        EnumWindows((h, l) => { if (IsOurs(h) && IsWindowVisible(h)) list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }

    // Brings one of our own windows to the front. Refuses any other window.
    public static bool BringOurs(IntPtr hwnd) {
        if (!IsOurs(hwnd)) return false;
        if (GameReason != null || OwnerReason != null || OwnerActive()) return false;
        SetForegroundWindow(hwnd);
        Thread.Sleep(150);
        return OursInFront();
    }

    // Minimizes every window of our process (the game rule). Returns how many.
    public static int MinimizeOurs() {
        int n = 0;
        foreach (var h in OurWindows()) if (IsOurs(h) && !IsIconic(h)) { ShowWindow(h, SW_MINIMIZE); n++; }
        return n;
    }

    // ---- Keyboard: only while our window is in front -----------------------------------
    static INPUT Key(ushort vk, ushort scan, uint flags) {
        var i = new INPUT(); i.type = INPUT_KEYBOARD;
        i.u.ki.wVk = vk; i.u.ki.wScan = scan; i.u.ki.dwFlags = flags;
        return i;
    }

    static bool Extended(ushort vk) {
        return (vk >= 0x21 && vk <= 0x2E) || vk == 0x5B || vk == 0x5C;  // PgUp..Del, arrows, Win
    }

    // The single place keys leave this module. The foreground is checked right before.
    static bool Send(List<INPUT> inputs) {
        if (GameReason != null) return false;
        if (OwnerReason != null || OwnerActive()) return false;
        if (!OursInFront()) return false;
        var arr = inputs.ToArray();
        lock (sendLock) {
            sending = true;
            try { return SendInput((uint)arr.Length, arr, Marshal.SizeOf(typeof(INPUT))) == (uint)arr.Length; }
            finally { lastSend = (uint)Environment.TickCount; sending = false; }
        }
    }

    // ---- The owner: is someone using the PC? -------------------------------------------
    static readonly object sendLock = new object();
    static volatile bool sending;
    static uint lastSend, watchFrom;
    public static volatile string OwnerReason;
    // Times the owner used another app during the run (not stopped: NetKitty was not in front).
    public static int OwnerSeen;

    static uint LastInput() {
        var i = new LASTINPUTINFO(); i.cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO));
        return GetLastInputInfo(ref i) ? i.dwTime : 0;
    }

    // NkLive marks its UI Automation actions (NkLive.Native.InAction, LastAction): an Invoke
    // registers as input too. Input during one, or up to 1.5 s after it, was ours.
    static System.Reflection.FieldInfo inAction, lastAction;
    static bool OursRecently() {
        if (inAction == null) {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies()) {
                var t = asm.GetType("NkLive.Native", false);
                if (t != null) { inAction = t.GetField("InAction"); lastAction = t.GetField("LastAction"); break; }
            }
            if (inAction == null) return false;
        }
        if ((bool)inAction.GetValue(null)) return true;
        uint ours = (uint)lastAction.GetValue(null);
        return ours != 0 && unchecked((int)(LastInput() - ours)) < 1500;
    }

    // When the last input came, against the watch start and our last send: for the log.
    public static string Describe() {
        uint last = LastInput();
        return "input at +" + unchecked((int)(last - watchFrom)) + " ms from the watch start, " +
            (lastSend == 0 ? "nothing sent yet" : "+" + unchecked((int)(last - lastSend)) + " ms after our last send");
    }

    // How long the PC has had no input at all.
    public static long IdleMs() { return (long)unchecked((uint)Environment.TickCount - LastInput()); }

    // From now on, any input that is not ours means the owner is back.
    public static void WatchOwnerFromNow() { watchFrom = (uint)Environment.TickCount; OwnerReason = null; OwnerSeen = 0; }

    // Input newer than the watch start and than our own last send (with a margin for the
    // send to land) came from the owner.
    public static bool OwnerActive() {
        if (watchFrom == 0 || sending || OursRecently()) return false;
        uint last = LastInput();
        int sinceWatch = unchecked((int)(last - watchFrom));
        int sinceSend = unchecked((int)(last - lastSend));
        return sinceWatch > 0 && (lastSend == 0 || sinceSend > 400);
    }

    // A chord: modifiers held (VK codes), then the key pressed and released.
    public static bool Chord(ushort[] mods, ushort vk) {
        var l = new List<INPUT>();
        foreach (var m in mods) l.Add(Key(m, 0, Extended(m) ? KEYEVENTF_EXTENDEDKEY : 0));
        l.Add(Key(vk, 0, Extended(vk) ? KEYEVENTF_EXTENDEDKEY : 0));
        l.Add(Key(vk, 0, KEYEVENTF_KEYUP | (Extended(vk) ? KEYEVENTF_EXTENDEDKEY : 0)));
        for (int i = mods.Length - 1; i >= 0; i--) l.Add(Key(mods[i], 0, KEYEVENTF_KEYUP | (Extended(mods[i]) ? KEYEVENTF_EXTENDEDKEY : 0)));
        return Send(l);
    }

    // Text as Unicode key events, a few characters at a time, each batch checked.
    public static bool Text(string text) {
        for (int i = 0; i < text.Length; i += 8) {
            var l = new List<INPUT>();
            foreach (char c in text.Substring(i, Math.Min(8, text.Length - i))) {
                if (c == '\n') { l.Add(Key(0x0D, 0, 0)); l.Add(Key(0x0D, 0, KEYEVENTF_KEYUP)); continue; }
                l.Add(Key(0, c, KEYEVENTF_UNICODE));
                l.Add(Key(0, c, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP));
            }
            if (!Send(l)) return false;
            Thread.Sleep(15);
        }
        return true;
    }

    // ---- The game watch ---------------------------------------------------------------
    // Games and anti-cheat that mean the owner is playing. Steam alone is fine.
    public static readonly Regex Games = new Regex(
        @"^(faceit.*|cs2|csgo|aces.*|ace-.*|sguard.*|dota2|valorant.*|riotclient.*|vgc|r5apex.*|fortniteclient.*|eldenring|pubg.*|tslgame|overwatch|rainbowsix.*|eac_launcher|easyanticheat.*|beservice.*)$",
        RegexOptions.IgnoreCase);
    // Fullscreen windows of these are not games: the desktop, the shell.
    static readonly Regex Shell = new Regex(
        @"^(explorer|shellexperiencehost|startmenuexperiencehost|searchhost|searchapp|lockapp|logonui|textinputhost)$",
        RegexOptions.IgnoreCase);

    public static volatile string GameReason;
    static Timer watch;

    static bool Fullscreen(IntPtr h) {
        RECT r;
        if (!GetWindowRect(h, out r)) return false;
        var mi = new MONITORINFO(); mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
        if (!GetMonitorInfo(MonitorFromWindow(h, 2), ref mi)) return false;
        return r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top &&
               r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
    }

    // Why it looks like a game is running now, or null.
    public static string CheckGame() {
        foreach (var p in Process.GetProcesses()) {
            string name; try { name = p.ProcessName; } catch { continue; }
            if (Games.IsMatch(name)) return "game process " + name;
        }
        IntPtr fg = GetForegroundWindow();
        if (fg != IntPtr.Zero && !IsOurs(fg) && Fullscreen(fg)) {
            uint pid; GetWindowThreadProcessId(fg, out pid);
            string name; try { name = Process.GetProcessById((int)pid).ProcessName; } catch { name = "?"; }
            if (!Shell.IsMatch(name)) return "fullscreen foreground " + name;
        }
        return null;
    }

    static void Tick() {
        if (GameReason != null || OwnerReason != null) return;
        if (OwnerActive()) {
            if (OursInFront()) {
                // His keys would land in NetKitty: give them back, and stop.
                OwnerReason = "input from the owner (" + Describe() + ")";
                MinimizeOurs();
                return;
            }
            // He is using another app; our window stays behind his, driven by UIA only.
            OwnerSeen++;
            watchFrom = LastInput();
        }
        string why = CheckGame();
        if (why == null) return;
        GameReason = why;
        MinimizeOurs();
    }

    public static void StartWatch() { GameReason = null; watch = new Timer(_ => Tick(), null, 0, 250); }
    public static void StopWatch() { if (watch != null) { watch.Dispose(); watch = null; } }
}
}
'@
}

$script:Results = New-Object System.Collections.Generic.List[string]
# Results note for a step that needs keys while Windows keeps another app in front.
$script:NeedsRunWithoutOwner = 'нужен прогон без владельца'

<# Throws when a game showed up or the owner came back (our windows are already minimized
   then). Call before every step. #>
function Assert-NkNoGame {
    $why = [NkLive.Normal]::GameReason
    if (-not $why) {
        $why = [NkLive.Normal]::CheckGame()
        if ($why) { [NkLive.Normal]::GameReason = $why; [void][NkLive.Normal]::MinimizeOurs() }
    }
    if ($why) { throw "GAME: $why; NetKitty minimized, run stopped" }
    if (-not [NkLive.Normal]::OwnerReason -and [NkLive.Normal]::OwnerActive() -and [NkLive.Normal]::OursInFront()) {
        [NkLive.Normal]::OwnerReason = "input from the owner ($([NkLive.Normal]::Describe()))"; [void][NkLive.Normal]::MinimizeOurs()
    }
    if ([NkLive.Normal]::OwnerReason) { throw "OWNER: $([NkLive.Normal]::OwnerReason); NetKitty minimized, run stopped" }
}

<# Waits until the PC has had no input for -Seconds (the owner is away), up to -TimeoutSec;
   throws OWNER: when he never is. #>
function Wait-NkOwnerIdle([int]$Seconds = 120, [int]$TimeoutSec = 1200) {
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    # Idle is not enough: a fullscreen video or a game in front gets no input either.
    while ([NkLive.Normal]::IdleMs() -lt $Seconds * 1000 -or [NkLive.Normal]::CheckGame()) {
        if ((Get-Date) -gt $deadline) { throw "OWNER: the PC was in use for $TimeoutSec s; not starting" }
        Start-Sleep -Seconds 5
    }
    Write-NkLog "the PC has been idle for $([math]::Round([NkLive.Normal]::IdleMs() / 1000)) s, nothing fullscreen in front"
}

<# Starts NetKitty maximized and in front, with its own data folder, and the game watch. #>
function Start-NetKittyNormal {
    param([Parameter(Mandatory)] [string]$Exe, [Parameter(Mandatory)] [string]$DataDir,
        [switch]$Fresh, [int]$TimeoutSec = 60, [hashtable]$Env = @{}, [int]$IdleSec = 15, [int]$IdleTimeoutSec = 1200)
    if (-not (Test-Path $Exe)) { throw "no NetKitty at $Exe" }
    Assert-NkNoGame
    Wait-NkOwnerIdle -Seconds $IdleSec -TimeoutSec $IdleTimeoutSec
    Assert-NkNoGame
    [NkLive.Normal]::WatchOwnerFromNow()
    if ($Fresh -and (Test-Path $DataDir)) { Remove-Item -Recurse -Force $DataDir }
    New-Item -ItemType Directory -Force $DataDir | Out-Null
    $env:NETKITTY_DATA_DIR = $DataDir
    Remove-Item Env:\NETKITTY_LIVE_MINIMIZED -ErrorAction SilentlyContinue
    # Live runs log every exception into their own data folder (App.LogFirstChanceExceptions).
    $env:NETKITTY_EXCEPTION_LOG = '1'
    foreach ($k in $Env.Keys) { Set-Item -Path "Env:\$k" -Value $Env[$k] }
    $id = [NkLive.Normal]::LaunchMaximized($Exe, (Split-Path -Parent $Exe))
    foreach ($k in $Env.Keys) { Remove-Item -Path "Env:\$k" -ErrorAction SilentlyContinue }
    [NkLive.Normal]::StartWatch()
    Write-NkLog "started NetKitty pid $id maximized (normal mode); data $DataDir"
    $proc = [Diagnostics.Process]::GetProcessById($id)
    try {
        $p = Register-NkProcess -Process $proc -TimeoutSec $TimeoutSec -Visible
        [void](Request-NkForeground)
    } catch {
        # A game, the owner or no window: the driver's finally has nothing to stop yet.
        [NkLive.Normal]::StopWatch()
        if (-not $proc.HasExited) { $proc.Kill(); [void]$proc.WaitForExit(5000) }
        Write-NkLog "NetKitty pid $id ended: the start did not complete"
        throw
    }
    return $p
}

<# Brings NetKitty's main window (or -Hwnd, one of ours) to the front. True when it is. #>
function Request-NkForeground([IntPtr]$Hwnd = [IntPtr]::Zero) {
    Assert-NkNoGame
    if ($Hwnd -eq [IntPtr]::Zero) { $Hwnd = Get-NkHwnd }
    if ([NkLive.Normal]::OursInFront()) { return $true }
    $ok = [NkLive.Normal]::BringOurs($Hwnd)
    Write-NkLog "foreground request: $(if ($ok) { 'ours now' } else { 'refused by Windows; foreground is ' + (Get-NkForeground) })"
    return $ok
}

$script:Vk = @{ CTRL = 0x11; SHIFT = 0x10; ALT = 0x12; WIN = 0x5B; TAB = 0x09; ENTER = 0x0D; ESC = 0x1B; SPACE = 0x20
    BACKSPACE = 0x08; DELETE = 0x2E; UP = 0x26; DOWN = 0x28; LEFT = 0x25; RIGHT = 0x27; HOME = 0x24; END = 0x23
    PGUP = 0x21; PGDN = 0x22; F2 = 0x71; F3 = 0x72; F5 = 0x74; F6 = 0x75; F10 = 0x79; OEM_PLUS = 0xBB; OEM_MINUS = 0xBD
    OEM_COMMA = 0xBC; OEM_PERIOD = 0xBE; OEM_4 = 0xDB; OEM_6 = 0xDD }

<# Keys need NetKitty in front. One polite request (SetForegroundWindow on our own window);
   if Windows refuses it, the step is skipped, never forced: NOFOCUS. #>
function Assert-NkInFront([string]$What) {
    if ([NkLive.Normal]::OursInFront()) { return }
    # Never pull the foreground while the owner is using the PC: his next key would land here.
    if ([NkLive.Normal]::IdleMs() -lt 10000) { throw "NOFOCUS: not $What`: the owner is using the PC" }
    if (-not (Request-NkForeground)) {
        throw "NOFOCUS: not $What`: Windows keeps $(Get-NkForeground) in front"
    }
    if (-not [NkLive.Normal]::OursInFront()) { throw "NOFOCUS: not $What`: NetKitty is not the foreground window" }
}

<# Sends a chord like 'Ctrl+Shift+T' or 'Enter', only if NetKitty is in front; throws otherwise. #>
function Send-NkChord([Parameter(Mandatory)] [string]$Chord) {
    Assert-NkNoGame
    $parts = $Chord -split '\+'
    $mods = @(); $key = $null
    foreach ($p in $parts) {
        $u = $p.ToUpperInvariant()
        if ($u -in 'CTRL', 'SHIFT', 'ALT', 'WIN') { $mods += [uint16]$script:Vk[$u]; continue }
        if ($script:Vk.ContainsKey($u)) { $key = [uint16]$script:Vk[$u] }
        elseif ($u -match '^[A-Z0-9]$') { $key = [uint16][char]$u }
        else { throw "unknown key $p" }
    }
    Assert-NkInFront "sending $Chord"
    if (-not [NkLive.Normal]::Chord([uint16[]]$mods, $key)) { throw "sending $Chord refused (foreground or game)" }
    Write-NkLog "keys $Chord"
    Start-Sleep -Milliseconds 250
}

<# Types text (\n is Enter), only if NetKitty is in front; throws otherwise. -Secret keeps it out of the log. #>
function Send-NkText([Parameter(Mandatory)] [string]$Text, [switch]$Secret) {
    Assert-NkNoGame
    Assert-NkInFront 'typing'
    if (-not [NkLive.Normal]::Text($Text)) { throw 'typing refused (foreground or game)' }
    Write-NkLog ('typed ' + $(if ($Secret) { '(hidden)' } else { "'" + ($Text -replace "`n", '\n') + "'" }))
    Start-Sleep -Milliseconds 200
}

<# Moves keyboard focus to one of our elements (UIA SetFocus), only while NetKitty is in front. #>
function Set-NkFocus([Parameter(Mandatory)] [string]$Id) {
    Assert-NkNoGame
    Assert-NkInFront "focusing $Id"
    # The one on screen: hidden tabs keep their views (and their ids) alive.
    [void](Find-NkElement -Id $Id)
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    $all = @((Get-NkWindow).FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond))
    $target = @($all | Where-Object { -not $_.Current.IsOffscreen }) + $all | Select-Object -First 1
    Use-NkUia { $target.SetFocus() }
    Write-NkLog "focus $Id"
    Start-Sleep -Milliseconds 200
}

<# Our window (the one being driven) to Normal at -Width x -Height, or -Maximized, through
   UIA's Window and Transform patterns. Only the NetKitty window this run started. #>
function Set-NkWindowSize([int]$Width, [int]$Height, [switch]$Maximized) {
    Assert-NkNoGame
    $w = Get-NkWindow
    if ($w.Current.ProcessId -ne [NkLive.Normal]::OurPid) { throw 'not our window' }
    $wp = $w.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)
    if ($Maximized) { Use-NkUia { $wp.SetWindowVisualState([System.Windows.Automation.WindowVisualState]::Maximized) }; Write-NkLog 'window maximized' }
    else {
        Use-NkUia { $wp.SetWindowVisualState([System.Windows.Automation.WindowVisualState]::Normal) }
        Start-Sleep -Milliseconds 300
        Use-NkUia { $w.GetCurrentPattern([System.Windows.Automation.TransformPattern]::Pattern).Resize($Width, $Height) }
        Write-NkLog "window ${Width}x$Height"
    }
    Start-Sleep -Milliseconds 600
}

<# One step of a walk: checks for a game first, records PASS/FAIL. A game stops the walk. #>
function Invoke-NkStep([Parameter(Mandatory)] [string]$Name, [Parameter(Mandatory)] [scriptblock]$Body) {
    Assert-NkNoGame
    try {
        & $Body
        $script:Results.Add("PASS $Name"); Write-NkLog "PASS $Name (idle $([NkLive.Normal]::IdleMs()) ms)"
    } catch {
        $msg = $_.Exception.Message
        if ($msg -like 'GAME:*' -or $msg -like 'OWNER:*') { $script:Results.Add("STOP $Name :: $msg"); throw }
        if ($msg -like 'NOFOCUS:*') {
            $script:Results.Add("SKIP $Name :: $script:NeedsRunWithoutOwner ($msg)"); Write-NkLog "SKIP $Name :: $msg"
            return
        }
        $script:Results.Add("FAIL $Name :: $msg"); Write-NkLog "FAIL $Name :: $msg"
    }
}

function Get-NkResults { return $script:Results.ToArray() }

<# Stops the game watch. Call in the driver's finally. #>
function Stop-NkNormal {
    [NkLive.Normal]::StopWatch()
    if ([NkLive.Normal]::GameReason) { Write-NkLog "GAME: $([NkLive.Normal]::GameReason)" }
    if ([NkLive.Normal]::OwnerReason) { Write-NkLog "OWNER: $([NkLive.Normal]::OwnerReason)" }
    if ([NkLive.Normal]::OwnerSeen -gt 0) { Write-NkLog "the owner used other apps during the run ($([NkLive.Normal]::OwnerSeen) times); NetKitty stayed behind" }
}

Export-ModuleMember -Function Assert-NkNoGame, Wait-NkOwnerIdle, Set-NkFocus, Set-NkWindowSize, Start-NetKittyNormal, Request-NkForeground, Send-NkChord, Send-NkText,
    Invoke-NkStep, Get-NkResults, Stop-NkNormal
