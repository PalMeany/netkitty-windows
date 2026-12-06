<# Normal-mode walk 4: palette quick connect, Jump To, split right and down, broadcast, save and
   restore a workspace, the local PowerShell terminal. #>
param([Parameter(Mandatory = $true)] [string]$Out, [string]$Exe = 'C:\nk\live\src\artifacts\publish\NetKitty.exe', [string]$Theme = 'dark')
. (Join-Path $PSScriptRoot 'NkWalk.ps1')
$DataDir = Join-Path $Out 'data'
if (Test-Path $DataDir) { Remove-Item -Recurse -Force $DataDir }
Prefs $DataDir @{ appearance = $Theme }
$W = Join-Path $Out 'w'; New-Item -ItemType Directory -Force $W | Out-Null
function TrustIfAsked { if (Find-NkElement -Id 'trustHostKey' -TimeoutSec 15 -Optional) { Invoke-NkElement -Id 'trustHostKey'; Start-Sleep 3 } }
function PickRow([string]$Prefix) {
    $r = Find-NkAll 'paletteRow' | Where-Object { $_.Current.Name -like "$Prefix*" } | Select-Object -First 1
    Expect ($null -ne $r) "no palette row '$Prefix': $((Names 'paletteRow') -join ' | ')"
    Use-NkUia { $r.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }; Start-Sleep 1
}
function Panes { return (Find-NkAll 'terminalPane').Count }
try {
    Start-NetKittyNormal -Exe $Exe -DataDir $DataDir | Out-Null
    Invoke-NkStep 'setup: vault, key, host' { Initialize-NkTestHost }
    Invoke-NkStep 'palette (Ctrl+K): find and connect' {
        Request-NkForeground | Out-Null; Send-NkChord 'Ctrl+K'
        Wait-NkElement -Id 'paletteField' | Out-Null
        Set-NkValue -Id 'paletteField' -Value 'testsshd'; Start-Sleep 1
        Tree 'palette'; Shot "30-palette-$Theme"
        PickRow 'testsshd'
        TrustIfAsked
        Wait-NkElement -Id 'terminal' -TimeoutSec 20 | Out-Null
    }
    Invoke-NkStep 'Jump To (Ctrl+Shift+J in a terminal)' {
        Request-NkForeground | Out-Null; Set-NkFocus 'terminal'
        Send-NkChord 'Ctrl+Shift+J'; Start-Sleep 1
        Tree 'jump'; Shot "31-jump-to-$Theme"
        Send-NkChord 'Esc'; Start-Sleep 1
    }
    Invoke-NkStep 'split right (Alt+Shift+=)' {
        Request-NkForeground | Out-Null; Set-NkFocus 'terminal'
        Send-NkChord 'Alt+Shift+OEM_PLUS'; Start-Sleep 1
        Tree 'split-pick'; Shot "32-split-pick-$Theme"
        if (Find-NkElement -Id 'paletteField' -TimeoutSec 2 -Optional) { Set-NkValue -Id 'paletteField' -Value 'testsshd'; Start-Sleep 1; PickRow 'testsshd' }
        TrustIfAsked; Start-Sleep 2
        Write-NkLog "panes: $(Panes)"
        Shot "33-split-right-$Theme"
        Expect ((Panes) -ge 2) "panes: $(Panes)"
    }
    Invoke-NkStep 'split down (Alt+Shift+-): 2D' {
        Request-NkForeground | Out-Null
        Send-NkChord 'Alt+Shift+OEM_MINUS'; Start-Sleep 1
        if (Find-NkElement -Id 'paletteField' -TimeoutSec 2 -Optional) { Set-NkValue -Id 'paletteField' -Value 'testsshd'; Start-Sleep 1; PickRow 'testsshd' }
        TrustIfAsked; Start-Sleep 3
        Tree 'split-2d'; Shot "34-split-2d-$Theme"
        Expect ((Panes) -ge 3) "panes: $(Panes)"
    }
    Invoke-NkStep 'broadcast (Ctrl+Shift+B) reaches every pane' {
        Request-NkForeground | Out-Null
        Send-NkChord 'Ctrl+Shift+B'; Start-Sleep 1
        Wait-NkElement -Id 'broadcastBar' -TimeoutSec 5 | Out-Null
        Shot "35-broadcast-$Theme"
        Request-NkForeground | Out-Null; Set-NkFocus 'terminal'
        Send-NkText "'bc' | Out-File -Append -Encoding ascii $W\bc.txt`n"; Start-Sleep 3
        $lines = @(Get-Content "$W\bc.txt" -ErrorAction SilentlyContinue).Count
        Write-NkLog "broadcast lines: $lines of $(Panes) panes"
        Expect ($lines -eq (Panes)) "broadcast wrote $lines lines for $(Panes) panes"
        Send-NkChord 'Ctrl+Shift+B'; Start-Sleep 1
    }
    Invoke-NkStep 'save workspace (Ctrl+Shift+S in a terminal)' {
        Request-NkForeground | Out-Null; Set-NkFocus 'terminal'
        Send-NkChord 'Ctrl+Shift+S'; Start-Sleep 1
        Wait-NkElement -Id 'workspaceName' -TimeoutSec 5 | Out-Null
        Set-NkValue -Id 'workspaceName' -Value 'trio'
        Shot "36-save-workspace-$Theme"
        Invoke-NkName 'Save'; Start-Sleep 1
    }
    Invoke-NkStep 'close the tab (Ctrl+Shift+W per pane), restore from the palette' {
        for ($i = 0; $i -lt 6 -and (Find-NkAll 'terminalPane').Count -gt 0; $i++) {
            Request-NkForeground | Out-Null
            try { Set-NkFocus 'terminal' } catch { }
            Send-NkChord 'Ctrl+Shift+W'; Start-Sleep 1
        }
        Tree 'after-close'
        Request-NkForeground | Out-Null; Send-NkChord 'Ctrl+K'
        Set-NkValue -Id 'paletteField' -Value 'trio'; Start-Sleep 1
        Shot "37-palette-workspace-$Theme"
        PickRow 'trio'
        TrustIfAsked; Start-Sleep 4
        Shot "38-workspace-restored-$Theme"
        Expect ((Panes) -ge 3) "restored panes: $(Panes)"
    }
    Invoke-NkStep 'local PowerShell (Ctrl+Alt+T)' {
        Request-NkForeground | Out-Null
        Send-NkChord 'Ctrl+Alt+T'; Start-Sleep 4
        Request-NkForeground | Out-Null
        $panes = Find-NkAll 'terminal'
        Set-NkFocus 'terminal'
        Send-NkText "'local-ok' | Out-File -Encoding ascii $W\local.txt`n"
        $t = Wait-NkFile "$W\local.txt" 15
        Expect ($t.Trim() -eq 'local-ok') "local.txt: '$t'"
        Shot "39-local-terminal-$Theme"
    }
} finally { Finish $DataDir }
