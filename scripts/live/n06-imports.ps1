<# Normal-mode walk 6: imports from test files in C:\nk\live\imports: ssh_config, known_hosts,
   CSV, a PuTTY .reg file. The PC's own PuTTY registry is never read. #>
param([Parameter(Mandatory = $true)] [string]$Out, [string]$Exe = 'C:\nk\live\src\artifacts\publish\NetKitty.exe', [string]$Theme = 'dark')
. (Join-Path $PSScriptRoot 'NkWalk.ps1')
$DataDir = Join-Path $Out 'data'
if (Test-Path $DataDir) { Remove-Item -Recurse -Force $DataDir }
Prefs $DataDir @{ appearance = $Theme }
$I = 'C:\nk\live\imports'
if (Test-Path $I) { Remove-Item -Recurse -Force $I }; New-Item -ItemType Directory -Force $I | Out-Null
@"
Host lab-web
    HostName 10.20.0.11
    User deploy
    Port 2201
Host lab-db
    HostName 10.20.0.12
    User postgres
Host *
    ServerAliveInterval 30
"@ | Set-Content -Encoding ascii "$I\config"
$pub = (Get-Content C:\nk\testsshd\host_ed25519.pub -Raw).Trim().Split(' ')
"[127.0.0.1]:2222 $($pub[0]) $($pub[1])" | Set-Content -Encoding ascii "$I\known_hosts"
@"
label,address,port,username,group,tags
csv-one,10.30.0.1,22,root,Imported/CSV,csv;test
csv-two,10.30.0.2,2222,admin,Imported/CSV,csv
"@ | Set-Content -Encoding ascii "$I\hosts.csv"
@"
Windows Registry Editor Version 5.00

[HKEY_CURRENT_USER\Software\SimonTatham\PuTTY\Sessions\putty-lab]
"HostName"="10.40.0.5"
"PortNumber"=dword:00000016
"UserName"="pi"
"Protocol"="ssh"
"@ | Set-Content -Encoding Unicode "$I\putty.reg"
try {
    Start-NetKittyNormal -Exe $Exe -DataDir $DataDir | Out-Null
    Invoke-NkStep 'vault' { Wait-NkElement -Id 'createLocalVault' -TimeoutSec 30 | Out-Null; Invoke-NkElement -Id 'createLocalVault'; Wait-NkElement -Id 'omnibox' -TimeoutSec 30 | Out-Null }
    Invoke-NkStep 'ssh_config import' {
        $s = Find-NkElement -Id 'addHost'; $p = $null
        [void]$s.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$p); Use-NkUia { $p.Expand() }; Start-Sleep -Milliseconds 500
        Invoke-NkNameLike 'Import from SSH Config' -Any
        Complete-NkOpenDialog "$I\config"
        Start-Sleep 2; Tree 'ssh-config-review'; Shot "70-ssh-config-review-$Theme"
        Invoke-NkNameLike 'Import'; Start-Sleep 2
        Shot "71-ssh-config-imported-$Theme"
        try { Invoke-NkNameLike 'OK' 2 } catch { try { Invoke-NkNameLike 'Done' 2 } catch { } }
        Start-Sleep 1
        $n = Names 'hostCard'
        Expect (($n -contains 'lab-web') -and ($n -contains 'lab-db')) "hosts: $($n -join ',')"
    }
    Invoke-NkStep 'known_hosts import' {
        Invoke-NkElement -Id 'sidebarKnownHosts'; Start-Sleep 1
        Invoke-NkElement -Id 'emptyImportKnownHosts'
        Complete-NkOpenDialog "$I\known_hosts"
        Start-Sleep 2; Tree 'known-hosts-review'; Shot "72-known-hosts-review-$Theme"
        Invoke-NkNameLike 'Import'; Start-Sleep 2
        Shot "73-known-hosts-imported-$Theme"
        try { Invoke-NkNameLike 'OK' 2 } catch { }
        Start-Sleep 1
        Expect ((Find-NkAll 'knownHostCard').Count -ge 1) 'no known host card'
        Shot "74-known-hosts-$Theme"
    }
    foreach ($src in @(@{ Name = 'CSV'; File = 'hosts.csv'; Expect = 'csv-one' }, @{ Name = 'PuTTY'; File = 'putty.reg'; Expect = 'putty-lab' })) {
        Invoke-NkStep "$($src.Name) import" {
            Invoke-NkElement -Id 'sidebarHosts'; Start-Sleep 1
            $s = Find-NkElement -Id 'addHost'; $p = $null
            [void]$s.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$p); Use-NkUia { $p.Expand() }; Start-Sleep -Milliseconds 500
            Invoke-NkNameLike 'Import Hosts' -Any; Start-Sleep 1
            Invoke-NkElement -Id "importSource.$($src.Name)"; Start-Sleep -Milliseconds 500
            Tree "import-$($src.Name)"; Shot "75-import-$($src.Name.ToLower())-$Theme"
            Invoke-NkElement -Id 'importChooseFile'
            Complete-NkOpenDialog "$I\$($src.File)"
            Start-Sleep 2; Shot "76-import-$($src.Name.ToLower())-review-$Theme"
            Invoke-NkNameLike 'Import '; Start-Sleep 2
            Shot "77-import-$($src.Name.ToLower())-done-$Theme"
            Invoke-NkNameLike 'Done'; Start-Sleep 1
            $all = @(Names 'hostCard') + @(Names 'groupCard')
            Write-NkLog "cards: $($all -join ', ')"
        }
    }
    Invoke-NkStep 'imported groups and hosts' { Shot "78-hosts-after-imports-$Theme"; Tree 'hosts-after-imports' }
} finally { Finish $DataDir }
