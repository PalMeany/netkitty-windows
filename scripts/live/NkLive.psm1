<#
  NkLive: drives NetKitty on the PC for live runs. Windows PowerShell 5.1.

  Everything here must run in the interactive desktop session (run-interactive.ps1 does
  that through a one-shot scheduled task): UI Automation and window capture cannot reach a
  window from an ssh session.

  Only UI Automation patterns are used: Invoke, Value, Toggle, SelectionItem,
  ExpandCollapse. No keystrokes or mouse input, global or otherwise. Captures are of the
  NetKitty window only (PrintWindow with PW_RENDERFULLCONTENT), never of the screen.
#>
Set-StrictMode -Version 2
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing

if (-not ('NkLive.Native' -as [type])) {
    Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
namespace NkLive {
public static class Native {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    const uint PW_RENDERFULLCONTENT = 2;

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

    // Physical pixels for window rects and captures.
    public static void DpiAware() { SetProcessDpiAwarenessContext(new IntPtr(-4)); }

    public static uint Dpi(IntPtr hwnd) { return GetDpiForWindow(hwnd); }

    public static bool Alive(IntPtr hwnd) { return IsWindow(hwnd); }

    // Renders only this window, from its own contents, into a PNG.
    public static string Capture(IntPtr hwnd, string path) {
        if (!IsWindow(hwnd)) return "no such window";
        if (IsIconic(hwnd)) return "the window is minimised";
        RECT r;
        if (!GetWindowRect(hwnd, out r)) return "GetWindowRect failed";
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w <= 0 || h <= 0) return "the window has no size";
        using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb)) {
            using (var g = Graphics.FromImage(bmp)) {
                IntPtr hdc = g.GetHdc();
                bool ok;
                try { ok = PrintWindow(hwnd, hdc, PW_RENDERFULLCONTENT); }
                finally { g.ReleaseHdc(hdc); }
                if (!ok) return "PrintWindow failed";
            }
            bmp.Save(path, ImageFormat.Png);
        }
        return null;
    }
}
}
'@
}
[NkLive.Native]::DpiAware()

$script:Process = $null
$script:Window = $null
$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]

function Write-NkLog([string]$Message) {
    $line = "[{0}] {1}" -f (Get-Date -Format 'HH:mm:ss.fff'), $Message
    Write-Host $line
}

<# Starts NetKitty with its own data folder and waits for its main window. #>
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
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $Exe
    $psi.WorkingDirectory = Split-Path -Parent $Exe
    $psi.UseShellExecute = $false
    $psi.EnvironmentVariables['NETKITTY_DATA_DIR'] = $DataDir
    $script:Process = [System.Diagnostics.Process]::Start($psi)
    Write-NkLog "started NetKitty pid $($script:Process.Id), data $DataDir"
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while ((Get-Date) -lt $deadline) {
        if ($script:Process.HasExited) { throw "NetKitty exited with code $($script:Process.ExitCode)" }
        $script:Process.Refresh()
        if ($script:Process.MainWindowHandle -ne [IntPtr]::Zero) {
            $script:Window = $AE::FromHandle($script:Process.MainWindowHandle)
            Write-NkLog "window 0x$($script:Process.MainWindowHandle.ToString('X')) '$($script:Process.MainWindowTitle)' dpi $([NkLive.Native]::Dpi($script:Process.MainWindowHandle))"
            return $script:Process
        }
        Start-Sleep -Milliseconds 250
    }
    throw "NetKitty showed no window in $TimeoutSec s"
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
        if ($found) { return $found }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    if ($Optional) { return $null }
    throw "no element with AutomationId '$Id'"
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

<# Activates an element through its pattern: Invoke, else Toggle, SelectionItem or ExpandCollapse. #>
function Invoke-NkElement {
    param([Parameter(Mandatory)] [string]$Id, [int]$TimeoutSec = 10)
    $e = Find-NkElement -Id $Id -TimeoutSec $TimeoutSec
    $p = Get-NkPattern $e ([System.Windows.Automation.InvokePattern]::Pattern)
    if ($p) { $p.Invoke(); Write-NkLog "invoke $Id"; return }
    $p = Get-NkPattern $e ([System.Windows.Automation.TogglePattern]::Pattern)
    if ($p) { $p.Toggle(); Write-NkLog "toggle $Id"; return }
    $p = Get-NkPattern $e ([System.Windows.Automation.SelectionItemPattern]::Pattern)
    if ($p) { $p.Select(); Write-NkLog "select $Id"; return }
    $p = Get-NkPattern $e ([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    if ($p) { $p.Expand(); Write-NkLog "expand $Id"; return }
    throw "'$Id' supports no Invoke, Toggle, SelectionItem or ExpandCollapse pattern"
}

<# Sets a text field through ValuePattern. -Secret keeps the value out of the log. #>
function Set-NkValue {
    param([Parameter(Mandatory)] [string]$Id, [Parameter(Mandatory)] [AllowEmptyString()] [string]$Value,
        [switch]$Secret, [int]$TimeoutSec = 10)
    $e = Find-NkElement -Id $Id -TimeoutSec $TimeoutSec
    $p = Get-NkPattern $e ([System.Windows.Automation.ValuePattern]::Pattern)
    if (-not $p) { throw "'$Id' has no ValuePattern" }
    $p.SetValue($Value)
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
        $pats = ($el.GetSupportedPatterns() | ForEach-Object { $_.ProgrammaticName -replace 'PatternIdentifiers.Pattern', '' }) -join ','
        $type = $c.ControlType.ProgrammaticName -replace 'ControlType.', ''
        $lines.Add(('{0}{1} "{2}" [{3}] {{{4}}}{5}' -f ('  ' * $level), $type, $c.Name, $c.AutomationId, $pats,
                $(if ($c.IsOffscreen) { ' offscreen' } else { '' })))
        $child = $walker.GetFirstChild($el)
        while ($child) { Walk $child ($level + 1); $child = $walker.GetNextSibling($child) }
    }
    Walk (Get-NkWindow) 0
    if ($Path) { $lines | Set-Content -Path $Path -Encoding UTF8; Write-NkLog "tree -> $Path ($($lines.Count) elements)" }
    return $lines
}

<# Captures the NetKitty window, and only it, to a PNG. #>
function Save-NkWindowPng {
    param([Parameter(Mandatory)] [string]$Path, [int]$SettleMs = 300)
    if (-not $script:Process) { throw 'NetKitty is not running' }
    Start-Sleep -Milliseconds $SettleMs
    $script:Process.Refresh()
    $err = [NkLive.Native]::Capture($script:Process.MainWindowHandle, $Path)
    if ($err) { throw "capture failed: $err" }
    Write-NkLog "shot -> $Path"
}

<# Closes NetKitty: asks the window to close, then ends the process if it lingers. #>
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
    Write-NkLog "NetKitty exited ($($script:Process.ExitCode))"
    $script:Process = $null
    $script:Window = $null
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

Export-ModuleMember -Function Write-NkLog, Start-NetKitty, Get-NkWindow, Find-NkElement, Find-NkElementByName,
    Invoke-NkElement, Set-NkValue, Get-NkValue, Wait-NkElement, Get-NkTree, Save-NkWindowPng, Stop-NetKitty,
    Get-NkSecretNamespace, Clear-NkSecrets
