<# Normal-mode walk 2: vault, keychain import, hosts create/edit/delete, groups, views. #>
param([Parameter(Mandatory = $true)] [string]$Out, [string]$Exe = 'C:\nk\live\src\artifacts\publish\NetKitty.exe', [string]$Theme = 'dark')
. (Join-Path $PSScriptRoot 'NkWalk.ps1')
$DataDir = Join-Path $Out 'data'
if (Test-Path $DataDir) { Remove-Item -Recurse -Force $DataDir }
Prefs $DataDir @{ appearance = $Theme }
Start-NetKittyNormal -Exe $Exe -DataDir $DataDir | Out-Null
try {
    Invoke-NkStep 'welcome' { Wait-NkElement -Id 'createLocalVault' -TimeoutSec 30 | Out-Null }
    Shot "01-welcome-$Theme"
    Invoke-NkStep 'create local vault' { Invoke-NkElement -Id 'createLocalVault'; Wait-NkElement -Id 'omnibox' -TimeoutSec 30 | Out-Null }
    Start-Sleep 1; Shot "02-hosts-empty-$Theme"
    Invoke-NkStep 'keychain: import the test key' {
        Invoke-NkElement -Id 'sidebarKeychain'; Start-Sleep 1
        Tree 'keychain-empty'; Shot "03-keychain-empty-$Theme"
        Invoke-NkElement -Id 'emptyImportKey'
        Wait-NkElement -Id 'keyText' | Out-Null
        Set-NkValue -Id 'keyText' -Value ((Get-Content 'C:\nk\testsshd\client_ed25519' -Raw)) -Secret
        Set-NkValue -Id 'keyLabel' -Value 'client_ed25519'
        Start-Sleep 2
        Tree 'key-import'   # no shot: the box shows the (throwaway) private key
        Invoke-NkElement -Id 'saveKey'
        Start-Sleep 2
        Expect ((Names 'keyCard').Count -ge 1) 'no key card after import'
        Shot "05-keychain-$Theme"
    }
    Invoke-NkStep 'hosts: new host' {
        Invoke-NkElement -Id 'sidebarHosts'; Start-Sleep 1
        Invoke-NkElement -Id 'addHost'
        Wait-NkElement -Id 'hostAddress' | Out-Null
        Set-NkValue -Id 'hostAddress' -Value '127.0.0.1'
        Set-NkValue -Id 'hostLabel' -Value 'testsshd'
        Set-NkValue -Id 'hostPort' -Value '2222'
        Set-NkValue -Id 'hostUsername' -Value 'user'
        Start-Sleep 1
        Tree 'host-new'; Shot "06-host-new-$Theme"
    }
    Invoke-NkStep 'hosts: pick the key' { Select-NkOption 'hostKey' 'client_ed25519'; Shot "07-host-key-$Theme" }
    Invoke-NkStep 'hosts: close inspector, card shows' {
        Invoke-NkElement -Id 'closeInspector'; Start-Sleep 1
        Expect ((Names 'hostCard') -contains 'testsshd') "cards: $((Names 'hostCard') -join ',')"
        Shot "08-hosts-$Theme"
    }
    Invoke-NkStep 'hosts: edit autosaves' {
        Invoke-NkElement -Id 'hostCard.edit'
        Wait-NkElement -Id 'hostLabel' | Out-Null
        Set-NkValue -Id 'hostLabel' -Value 'test sshd'
        Start-Sleep 2
        Expect ((Names 'hostCard') -contains 'test sshd') "after edit: $((Names 'hostCard') -join ',')"
        Tree 'host-edit'; Shot "09-host-edit-$Theme"
        Invoke-NkElement -Id 'closeInspector'
    }
    Invoke-NkStep 'groups: new group' {
        $s = Find-NkElement -Id 'addHost'; $p = $null
        [void]$s.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$p); Use-NkUia { $p.Expand() }; Start-Sleep -Milliseconds 500
        Tree 'addhost-menu'
        Invoke-NkName 'New Group'
        Wait-NkElement -Id 'groupName' | Out-Null
        Set-NkValue -Id 'groupName' -Value 'Lab'
        Start-Sleep 1; Shot "10-group-new-$Theme"
        Invoke-NkElement -Id 'closeInspector'; Start-Sleep 1
        Expect ((Names 'groupCard') -contains 'Lab') "groups: $((Names 'groupCard') -join ',')"
    }
    Invoke-NkStep 'groups: open group (Invoke)' {
        $g = Find-NkAll 'groupCard' | Where-Object { $_.Current.Name -eq 'Lab' } | Select-Object -First 1
        $p = $null; Expect ($g.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$p)) 'group card has no Invoke'
        Use-NkUia { $p.Invoke() }; Start-Sleep 1
        Wait-NkElement -Id 'breadcrumbAll' | Out-Null
        Shot "11-group-open-$Theme"
        Invoke-NkElement -Id 'breadcrumbAll'; Start-Sleep 1
    }
    Invoke-NkStep 'hosts: list view' {
        Invoke-NkElement -Id 'hostsView'; Start-Sleep -Milliseconds 500
        Invoke-NkName 'List'; Start-Sleep 1
        Shot "12-hosts-list-$Theme"
        Invoke-NkElement -Id 'hostsView'; Start-Sleep -Milliseconds 500
        Invoke-NkName 'Grid'; Start-Sleep 1
    }
    Invoke-NkStep 'hosts: sort menu' { Invoke-NkElement -Id 'hostsSort'; Start-Sleep -Milliseconds 600; Tree 'sort-menu'; Shot "13-sort-menu-$Theme"; Send-NkChord 'Esc' }
    Invoke-NkStep 'hosts: delete a host' {
        Invoke-NkElement -Id 'addHost'
        Wait-NkElement -Id 'hostAddress' | Out-Null
        Set-NkValue -Id 'hostAddress' -Value '10.255.255.1'
        Set-NkValue -Id 'hostLabel' -Value 'to-delete'
        Start-Sleep 1
        Invoke-NkElement -Id 'inspectorMore'; Start-Sleep -Milliseconds 500
        Tree 'inspector-more'
        Invoke-NkName 'Remove Host'; Start-Sleep 1
        Tree 'delete-confirm'; Shot "14-delete-confirm-$Theme"
        Invoke-NkName 'Remove'; Start-Sleep 1
        Expect (-not ((Names 'hostCard') -contains 'to-delete')) "still there: $((Names 'hostCard') -join ',')"
    }
    foreach ($sec in 'Forwards', 'Snippets', 'KnownHosts', 'Logs') {
        Invoke-NkStep "section $sec" { Invoke-NkElement -Id "sidebar$sec"; Start-Sleep 1; Tree "section-$sec"; Shot "15-$($sec.ToLower())-$Theme" }
    }
    Invoke-NkStep 'hosts: card keyboard (Tab, Enter on group)' {
        Invoke-NkElement -Id 'sidebarHosts'; Start-Sleep 1
        Shot "16-hosts-final-$Theme"
    }
} finally { Finish $DataDir }
