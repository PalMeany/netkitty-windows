<# Normal-mode probe: the test-host setup and the connection, with a tree at each point. #>
param([Parameter(Mandatory = $true)] [string]$Out, [string]$Exe = 'C:\nk\live\src\artifacts\publish\NetKitty.exe')
. (Join-Path $PSScriptRoot 'NkWalk.ps1')
$DataDir = Join-Path $Out 'data'
try {
    Start-NetKittyNormal -Exe $Exe -DataDir $DataDir -Fresh | Out-Null
    Invoke-NkStep 'vault' { Wait-NkElement -Id 'createLocalVault' -TimeoutSec 30 | Out-Null; Invoke-NkElement -Id 'createLocalVault'; Wait-NkElement -Id 'omnibox' -TimeoutSec 30 | Out-Null }
    Invoke-NkStep 'key import' {
        Invoke-NkElement -Id 'sidebarKeychain'; Start-Sleep 1
        Invoke-NkElement -Id 'emptyImportKey'; Wait-NkElement -Id 'keyText' | Out-Null
        Set-NkValue -Id 'keyText' -Value (Get-Content 'C:\nk\testsshd\client_ed25519' -Raw) -Secret
        Set-NkValue -Id 'keyLabel' -Value 'client_ed25519'
        Start-Sleep 2; Tree 'a-before-save'
        Invoke-NkElement -Id 'saveKey'; Start-Sleep 2
        Tree 'b-after-save'; Shot '05-keychain'
        Expect ((Names 'keyCard') -contains 'client_ed25519') "key cards: $((Names 'keyCard') -join ',')"
    }
    Invoke-NkStep 'host' {
        Invoke-NkElement -Id 'sidebarHosts'; Start-Sleep 1
        Invoke-NkElement -Id 'addHost'; Wait-NkElement -Id 'hostAddress' | Out-Null
        Set-NkValue -Id 'hostAddress' -Value '127.0.0.1'; Set-NkValue -Id 'hostLabel' -Value 'testsshd'
        Set-NkValue -Id 'hostPort' -Value '2222'; Set-NkValue -Id 'hostUsername' -Value 'user'
        Start-Sleep 1
        Select-NkOption 'hostKey' 'client_ed25519'
        Tree 'd-after-pick'; Shot '07-host-with-key'
        Invoke-NkElement -Id 'closeInspector'; Start-Sleep 1
        Shot '08-hosts'
    }
    Invoke-NkStep 'connect' {
        Open-NkCard 'hostCard' 'testsshd'
        Start-Sleep 6; Tree 'e-connecting'; Shot '20-connecting'
        Wait-NkElement -Id 'trustHostKey' -TimeoutSec 20 | Out-Null
        Shot '21-host-key'
        Invoke-NkElement -Id 'trustHostKey'; Start-Sleep 5
        Tree 'f-terminal'; Shot '22-terminal'
    }
} finally { Finish $DataDir }
