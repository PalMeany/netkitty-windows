<# Normal-mode walk 5: SFTP both ways, rename, delete, new folder, filter; a local port forward
   that really forwards; a snippet run on the host. The remote pane opens in the user's home,
   which is the owner's: no screenshot or tree is taken until both panes are inside C:\nk\live,
   and nothing is renamed or deleted unless the crumbs say so. #>
param([Parameter(Mandatory = $true)] [string]$Out, [string]$Exe = 'C:\nk\live\src\artifacts\publish\NetKitty.exe', [string]$Theme = 'dark')
. (Join-Path $PSScriptRoot 'NkWalk.ps1')
$DataDir = Join-Path $Out 'data'
if (Test-Path $DataDir) { Remove-Item -Recurse -Force $DataDir }
Prefs $DataDir @{ appearance = $Theme }
$Run = Split-Path -Leaf $Out
$Local = 'C:\nk\live\sftplocal'; $Remote = 'C:\nk\live\sftproot'
foreach ($d in $Local, $Remote) { if (Test-Path $d) { Remove-Item -Recurse -Force $d }; New-Item -ItemType Directory -Force $d | Out-Null }
'upload me' | Set-Content "$Local\up.txt"; 'download me' | Set-Content "$Remote\down.txt"; 'delete me' | Set-Content "$Remote\gone.txt"
function InLive([string]$Pane, [string]$Leaf) {
    $c = Get-NkCrumbs $Pane
    if ($c.Count -lt 3 -or $c[-1] -ne $Leaf -or $c[-2] -ne 'live' -or $c[-3] -ne 'nk') { throw "$Pane is not in C:\nk\live\$Leaf (crumbs: $($c.Count))" }
}
# From wherever the pane starts, to C:\ by its first crumb after the drive, then down.
function GoToLive([string]$Pane, [string]$Table, [string]$Leaf) {
    $c = Get-NkCrumbs $Pane
    $drive = Find-NkIn $Pane -Id 'sftpCrumb0'
    $p = $null; [void]$drive.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$p); Use-NkUia { $p.Invoke() }; Start-Sleep 2
    $c = Get-NkCrumbs $Pane
    if ($c.Count -gt 1) {   # crumb 0 may be "This PC" / "/": then C: is crumb 1
        $drive = Find-NkIn $Pane -Id 'sftpCrumb1'; [void]$drive.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$p); Use-NkUia { $p.Invoke() }; Start-Sleep 2
    }
    foreach ($n in 'nk', 'live', $Leaf) { Open-NkRow $Pane $Table $n }
    InLive $Pane $Leaf
}
try {
    Start-NetKittyNormal -Exe $Exe -DataDir $DataDir | Out-Null
    Invoke-NkStep 'setup: vault, key, host' { Initialize-NkTestHost }
    Invoke-NkStep 'sftp: open the tab' { Invoke-NkElement -Id 'tabSFTP'; Start-Sleep 2; Wait-NkElement -Id 'sftpRightPane' | Out-Null }
    Invoke-NkStep 'sftp: local pane to C:\nk\live\sftplocal' { GoToLive 'sftpLeftPane' 'localTable' 'sftplocal' }
    Invoke-NkStep 'sftp: right pane connects to the host' {
        $row = Find-NkIn 'sftpRightPane' -Name 'testsshd'
        $p = $null
        if ($row.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$p)) { Use-NkUia { $p.Invoke() } }
        elseif ($row.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$p)) { Use-NkUia { $p.Select() }; Request-NkForeground | Out-Null; Send-NkChord 'Enter' }
        else { throw 'host row has no pattern' }
        $t = Find-NkElementByName -Name 'Trust and Connect' -TimeoutSec 25
        try { InLive 'sftpLeftPane' 'sftplocal'; Shot "50-sftp-host-key-$Theme" } catch { }
        Invoke-NkName 'Trust and Connect'; Start-Sleep 3
        Wait-NkElement -Id 'sftpTable' -TimeoutSec 20 | Out-Null
    }
    Invoke-NkStep 'sftp: remote pane to C:\nk\live\sftproot' { GoToLive 'sftpRightPane' 'sftpTable' 'sftproot' }
    Invoke-NkStep 'sftp: both panes in C:\nk\live' {
        InLive 'sftpLeftPane' 'sftplocal'; InLive 'sftpRightPane' 'sftproot'   # only then a tree and a shot
        Tree 'sftp'; Shot "51-sftp-$Theme"
    }
    Invoke-NkStep 'sftp: upload (local -> remote)' {
        InLive 'sftpLeftPane' 'sftplocal'; InLive 'sftpRightPane' 'sftproot'
        [void](Select-NkRow 'sftpLeftPane' 'up.txt')
        Invoke-NkAction 'localActions' 'actionSend'; Start-Sleep 3
        Expect (Test-Path "$Remote\up.txt") 'up.txt did not reach the remote folder'
        Shot "52-sftp-uploaded-$Theme"
    }
    Invoke-NkStep 'sftp: download (remote -> local)' {
        InLive 'sftpRightPane' 'sftproot'
        [void](Select-NkRow 'sftpRightPane' 'down.txt')
        Invoke-NkAction 'sftpActions' 'actionSend'; Start-Sleep 3
        Expect (Test-Path "$Local\down.txt") 'down.txt did not reach the local folder'
    }
    Invoke-NkStep 'sftp: new folder (remote)' {
        InLive 'sftpRightPane' 'sftproot'
        Invoke-NkAction 'sftpActions' 'actionNewFolder'
        Wait-NkElement -Id 'sftpName' | Out-Null
        Set-NkValue -Id 'sftpName' -Value 'made-here'
        Shot "53-sftp-new-folder-$Theme"
        Invoke-NkName 'Create'; Start-Sleep 2
        Expect (Test-Path "$Remote\made-here") 'no made-here folder'
    }
    Invoke-NkStep 'sftp: rename (remote, F2)' {
        InLive 'sftpRightPane' 'sftproot'
        [void](Select-NkRow 'sftpRightPane' 'up.txt')
        Request-NkForeground | Out-Null; Set-NkFocus 'sftpTable'; Send-NkChord 'F2'
        Wait-NkElement -Id 'sftpName' | Out-Null
        Set-NkValue -Id 'sftpName' -Value 'renamed.txt'
        Invoke-NkName 'Rename'; Start-Sleep 2
        Expect ((Test-Path "$Remote\renamed.txt") -and -not (Test-Path "$Remote\up.txt")) 'rename did not happen'
    }
    Invoke-NkStep 'sftp: delete (remote, Delete key)' {
        InLive 'sftpRightPane' 'sftproot'
        [void](Select-NkRow 'sftpRightPane' 'gone.txt')
        Request-NkForeground | Out-Null; Set-NkFocus 'sftpTable'; Send-NkChord 'Delete'; Start-Sleep 1
        Tree 'sftp-delete'; Shot "54-sftp-delete-confirm-$Theme"
        InLive 'sftpRightPane' 'sftproot'
        Invoke-NkName 'Delete'; Start-Sleep 2
        Expect (-not (Test-Path "$Remote\gone.txt")) 'gone.txt is still there'
    }
    Invoke-NkStep 'sftp: filter' {
        InLive 'sftpRightPane' 'sftproot'
        $f = Find-NkIn 'sftpRightPane' -Id 'filter'; $p = $null
        if ($f.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$p)) { Use-NkUia { $p.Invoke() } } else { $f.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle() }
        Start-Sleep -Milliseconds 500
        $box = Find-NkIn 'sftpRightPane' -Id 'filterField'
        Use-NkUia { $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('renamed') }; Start-Sleep 1
        Shot "55-sftp-filter-$Theme"
        $left = try { Find-NkIn 'sftpRightPane' -Name 'down.txt' -TimeoutSec 1 } catch { $null }
        Expect ($null -eq $left) 'filter left down.txt'
    }
    Invoke-NkStep 'forward: local 127.0.0.1:2290 -> 127.0.0.1:2222 through the host' {
        Invoke-NkElement -Id 'tabVaults'; Start-Sleep 1
        Invoke-NkElement -Id 'sidebarForwards'; Start-Sleep 1
        Shot "56-forwards-empty-$Theme"
        Invoke-NkElement -Id 'emptyNewForward'; Start-Sleep 1
        Tree 'forward-wizard'; Shot "57-forward-wizard-$Theme"
        if (Find-NkElement -Id 'forwardWizardSkip' -TimeoutSec 2 -Optional) { Invoke-NkElement -Id 'forwardWizardSkip'; Start-Sleep 1 }
        Set-NkValue -Id 'forwardLabel' -Value 'to sshd'
        Select-NkOption 'forwardHost' 'testsshd'
        Set-NkValue -Id 'forwardPort' -Value '2290'
        Set-NkValue -Id 'forwardDest' -Value '127.0.0.1'
        Set-NkValue -Id 'forwardDestPort' -Value '2222'
        Start-Sleep 1; Tree 'forward-form'; Shot "58-forward-form-$Theme"
        Invoke-NkElement -Id 'forwardFooterStart'; Start-Sleep 3
        try { Invoke-NkNameLike 'Trust and Connect' 10 } catch { }
        Start-Sleep 4
        Shot "59-forward-running-$Theme"
        $c = New-Object Net.Sockets.TcpClient; $c.Connect('127.0.0.1', 2290)
        $s = $c.GetStream(); $s.ReadTimeout = 5000; $buf = New-Object byte[] 64; $n = $s.Read($buf, 0, 64); $c.Close()
        $banner = [Text.Encoding]::ASCII.GetString($buf, 0, $n)
        Expect ($banner -like 'SSH-2.0-*') "no ssh banner through the forward: '$banner'"
        Invoke-NkElement -Id 'forwardFooterStop'; Start-Sleep 1
    }
    Invoke-NkStep 'snippet: create and run on the host' {
        try { Invoke-NkElement -Id 'closeInspector' -TimeoutSec 2 } catch { }
        Invoke-NkElement -Id 'sidebarSnippets'; Start-Sleep 1
        Invoke-NkElement -Id 'emptyNewSnippet'; Start-Sleep 1
        Set-NkValue -Id 'snippetLabel' -Value 'write marker'
        Set-NkValue -Id 'snippetScript' -Value "'snippet-ran' | Out-File -Encoding ascii C:\nk\live\out\$Run\snippet.txt"
        Select-NkOption 'snippetAddTarget' 'testsshd'
        Start-Sleep 1; Tree 'snippet'; Shot "60-snippet-$Theme"
        Invoke-NkElement -Id 'runSnippet'
        if (Find-NkElement -Id 'trustHostKey' -TimeoutSec 15 -Optional) { Invoke-NkElement -Id 'trustHostKey' }
        $txt = Wait-NkFile "C:\nk\live\out\$Run\snippet.txt" 30
        Expect ($txt.Trim() -eq 'snippet-ran') "snippet.txt: '$txt'"
        Shot "61-snippet-ran-$Theme"
    }
} finally { Finish $DataDir }
