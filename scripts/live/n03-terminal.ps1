<# Normal-mode walk 3: ssh to the test sshd; host key; typing; resize; search; themes; tabs and hotkeys; reconnect. #>
param([Parameter(Mandatory = $true)] [string]$Out, [string]$Exe = 'C:\nk\live\src\artifacts\publish\NetKitty.exe', [string]$Theme = 'dark')
. (Join-Path $PSScriptRoot 'NkWalk.ps1')
$DataDir = Join-Path $Out 'data'
if (Test-Path $DataDir) { Remove-Item -Recurse -Force $DataDir }
Prefs $DataDir @{ appearance = $Theme }
$W = Join-Path $Out 'w'; New-Item -ItemType Directory -Force $W | Out-Null
try {
    Start-NetKittyNormal -Exe $Exe -DataDir $DataDir | Out-Null
    Invoke-NkStep 'setup: vault, key, host' { Initialize-NkTestHost }
    Invoke-NkStep 'connect: host key prompt' {
        Open-NkCard 'hostCard' 'testsshd'
        Wait-NkElement -Id 'trustHostKey' -TimeoutSec 25 | Out-Null
        Tree 'host-key'; Shot "20-host-key-$Theme"
    }
    Invoke-NkStep 'connect: trust and open the terminal' {
        Invoke-NkElement -Id 'trustHostKey'
        Wait-NkElement -Id 'trustHostKey' -Gone -TimeoutSec 25
        Start-Sleep 3
        Tree 'terminal'; Shot "21-terminal-$Theme"
    }
    Invoke-NkStep 'terminal: typing reaches the shell' {
        Request-NkForeground | Out-Null
        Set-NkFocus 'terminal'
        Send-NkText "'nk-typed' | Out-File -Encoding ascii $W\typed.txt`n"
        $t = Wait-NkFile "$W\typed.txt"
        Expect ($t.Trim() -eq 'nk-typed') "typed.txt: '$t'"
        Send-NkText "Get-ChildItem C:\nk\testsshd | Select-Object Name`n"; Start-Sleep 1
        Shot "22-terminal-output-$Theme"
    }
    Invoke-NkStep 'terminal: resize follows the window' {
        Send-NkText "`$Host.UI.RawUI.WindowSize.Width | Out-File -Encoding ascii $W\w1.txt`n"
        $w1 = [int](Wait-NkFile "$W\w1.txt").Trim()
        Set-NkWindowSize -Width 900 -Height 640; Start-Sleep 1
        Request-NkForeground | Out-Null; Set-NkFocus 'terminal'
        Send-NkText "`$Host.UI.RawUI.WindowSize.Width | Out-File -Encoding ascii $W\w2.txt`n"
        $w2 = [int](Wait-NkFile "$W\w2.txt").Trim()
        Write-NkLog "columns $w1 -> $w2"
        Shot "23-terminal-small-$Theme"
        Set-NkWindowSize -Maximized; Start-Sleep 1
        Expect ($w2 -lt $w1) "columns did not shrink: $w1 -> $w2"
    }
    Invoke-NkStep 'terminal: Ctrl+F opens search' {
        Request-NkForeground | Out-Null; Set-NkFocus 'terminal'
        Send-NkText "Write-Output needle-123`n"; Start-Sleep 1
        Send-NkChord 'Ctrl+F'; Start-Sleep 1
        Tree 'search'; Shot "24-search-$Theme"
    }
    Invoke-NkStep 'terminal: side panel appearance' {
        Invoke-NkElement -Id 'panelAppearance' -TimeoutSec 5; Start-Sleep 1
        Tree 'appearance'; Shot "25-appearance-$Theme"
    }
    Invoke-NkStep 'tabs: Ctrl+Shift+T reopens/new, Ctrl+Tab, Ctrl+1' {
        Request-NkForeground | Out-Null; Set-NkFocus 'terminal'
        $before = (Find-NkAll 'sessionTab').Count
        Send-NkChord 'Ctrl+Shift+T'; Start-Sleep 2
        Tree 'after-ctrl-shift-t'; Shot "26-new-tab-$Theme"
        Write-NkLog "session tabs $before -> $((Find-NkAll 'sessionTab').Count)"
        Send-NkChord 'Esc'; Start-Sleep 1
        Send-NkChord 'Ctrl+1'; Start-Sleep 1; Shot "27-ctrl1-$Theme"
        Send-NkChord 'Ctrl+Tab'; Start-Sleep 1; Shot "28-ctrl-tab-$Theme"
    }
    Invoke-NkStep 'terminal: exit ends the session, reconnect' {
        Request-NkForeground | Out-Null
        Invoke-NkName 'testsshd'; Start-Sleep 1
        Set-NkFocus 'terminal'
        Send-NkText "exit`n"
        Wait-NkElement -Id 'sessionEndedBar' -TimeoutSec 15 | Out-Null
        Tree 'ended'; Shot "29-session-ended-$Theme"
        Invoke-NkElement -Id 'reconnect'
        Wait-NkElement -Id 'sessionEndedBar' -Gone -TimeoutSec 20
        Start-Sleep 2; Shot "30-reconnected-$Theme"
    }
} finally { Finish $DataDir }
