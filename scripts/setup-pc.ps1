<#
.SYNOPSIS
  Installs the NetKitty Windows toolchain, once and idempotently, then writes C:\nk\TOOLCHAIN_READY.

.DESCRIPTION
  Each tool is checked first and installed with winget only when it is missing:
    - .NET 10 SDK                 (Microsoft.DotNet.SDK.10)
    - VS 2022 Build Tools          (Microsoft.VisualStudio.2022.BuildTools), C++ workload and a
                                   Windows 11 SDK; an existing VS 2022 with them is reused
    - Rust via rustup, msvc host   (Rustlang.Rustup)
    - CMake                        (Kitware.CMake)
    - NASM                         (NASM.NASM), for aws-lc-sys
    - Git                          (Git.Git)
  Nothing else is changed: no system PATH edits (build-core.ps1 finds cmake and nasm itself),
  no settings. Run it elevated (an ssh logon of an administrator is). Windows PowerShell 5.1.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File setup-pc.ps1
#>
[CmdletBinding()]
param(
    [string]$Root = 'C:\nk',
    [switch]$Force
)
# Continue, not Stop: Windows PowerShell 5.1 turns a native tool's stderr into terminating
# errors under Stop. Failures are checked and thrown explicitly.
$ErrorActionPreference = 'Continue'
$ProgressPreference = 'SilentlyContinue'

function Say($m) { Write-Host "[setup] $m" }

function Refresh-Path {
    $machine = [Environment]::GetEnvironmentVariable('Path', 'Machine')
    $user = [Environment]::GetEnvironmentVariable('Path', 'User')
    $env:Path = "$machine;$user;$env:USERPROFILE\.cargo\bin"
}

function Winget-Install([string]$Id, [string[]]$Extra = @()) {
    Say "winget install $Id"
    $wargs = @('install', '--id', $Id, '--exact', '--source', 'winget', '--silent',
        '--accept-package-agreements', '--accept-source-agreements', '--disable-interactivity') + $Extra
    & winget @wargs
    # 0: installed; -1978335189 (0x8A15002B): no applicable upgrade / already installed.
    if ($LASTEXITCODE -ne 0 -and $LASTEXITCODE -ne -1978335189) {
        throw "winget install $Id failed with exit code $LASTEXITCODE"
    }
    Refresh-Path
}

function Find-Exe([string]$Name, [string[]]$Candidates) {
    $cmd = Get-Command $Name -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    foreach ($c in $Candidates) { if (Test-Path $c) { return $c } }
    return $null
}

New-Item -ItemType Directory -Force $Root | Out-Null
$ready = Join-Path $Root 'TOOLCHAIN_READY'
if ((Test-Path $ready) -and -not $Force) {
    Say "$ready exists; checking anyway"
}
Refresh-Path

# --- .NET 10 SDK ------------------------------------------------------------------------
$dotnet = Find-Exe 'dotnet' @("$env:ProgramFiles\dotnet\dotnet.exe")
$hasNet10 = $false
if ($dotnet) { $hasNet10 = [bool](& $dotnet --list-sdks | Where-Object { $_ -match '^10\.' }) }
if (-not $hasNet10) { Winget-Install 'Microsoft.DotNet.SDK.10' }
else { Say '.NET 10 SDK present' }

# --- VS 2022 Build Tools: C++ tools and a Windows 11 SDK ---------------------------------
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vcTools = 'Microsoft.VisualStudio.Component.VC.Tools.x86.x64'
$win11Sdk = 'Microsoft.VisualStudio.Component.Windows11SDK.22621'
function Find-VS {
    if (-not (Test-Path $vswhere)) { return $null }
    $path = & $vswhere -version '[17.0,18.0)' -products * -requires $vcTools -property installationPath |
        Select-Object -First 1
    return $path
}
function Has-Win11Sdk {
    $inc = "${env:ProgramFiles(x86)}\Windows Kits\10\Include"
    if (-not (Test-Path $inc)) { return $false }
    return [bool](Get-ChildItem $inc -Directory | Where-Object {
        $_.Name -match '^10\.0\.(\d+)\.' -and [int]$Matches[1] -ge 22000 })
}
$vs = Find-VS
if (-not $vs -or -not (Has-Win11Sdk)) {
    $buildTools = $null
    if (Test-Path $vswhere) {
        $buildTools = & $vswhere -version '[17.0,18.0)' -products Microsoft.VisualStudio.Product.BuildTools -property installationPath |
            Select-Object -First 1
    }
    if ($buildTools) {
        Say "adding the C++ workload and Windows 11 SDK to $buildTools"
        $installer = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vs_installer.exe"
        $p = Start-Process -FilePath $installer -Wait -PassThru -ArgumentList @(
            'modify', '--installPath', "`"$buildTools`"",
            '--add', 'Microsoft.VisualStudio.Workload.VCTools', '--add', $vcTools, '--add', $win11Sdk,
            '--includeRecommended', '--quiet', '--norestart')
        if ($p.ExitCode -ne 0 -and $p.ExitCode -ne 3010) { throw "vs_installer modify failed: $($p.ExitCode)" }
    } else {
        Winget-Install 'Microsoft.VisualStudio.2022.BuildTools' @('--override',
            "--wait --quiet --norestart --add Microsoft.VisualStudio.Workload.VCTools --add $vcTools --add $win11Sdk --includeRecommended")
    }
    $vs = Find-VS
    if (-not $vs) { throw 'VS 2022 C++ tools are still missing after the install' }
} else {
    Say "VS 2022 with C++ tools present: $vs"
}

# --- Rust (rustup, msvc host) ----------------------------------------------------------
$rustup = Find-Exe 'rustup' @("$env:USERPROFILE\.cargo\bin\rustup.exe")
if (-not $rustup) {
    Winget-Install 'Rustlang.Rustup'
    $rustup = Find-Exe 'rustup' @("$env:USERPROFILE\.cargo\bin\rustup.exe")
    if (-not $rustup) { throw 'rustup is missing after the install' }
}
$hostTriple = "$(& $rustup show 2>$null | Select-String 'Default host:')"
if ($hostTriple -notmatch 'msvc') {
    Say 'setting the msvc host'
    & $rustup set default-host x86_64-pc-windows-msvc
}
if (-not (& $rustup toolchain list | Select-String 'msvc')) {
    & $rustup toolchain install stable-x86_64-pc-windows-msvc --profile minimal
}
Say ("rust: " + ((& $rustup --version 2>$null) -join ' '))

# --- CMake, NASM, Git -------------------------------------------------------------------
$cmake = Find-Exe 'cmake' @("$env:ProgramFiles\CMake\bin\cmake.exe")
if (-not $cmake) { Winget-Install 'Kitware.CMake' } else { Say "cmake present: $cmake" }
$nasm = Find-Exe 'nasm' @("$env:ProgramFiles\NASM\nasm.exe", "$env:LOCALAPPDATA\bin\NASM\nasm.exe")
if (-not $nasm) { Winget-Install 'NASM.NASM' } else { Say "nasm present: $nasm" }
$git = Find-Exe 'git' @("$env:ProgramFiles\Git\cmd\git.exe")
if (-not $git) { Winget-Install 'Git.Git' } else { Say "git present: $git" }

# --- Check everything and write the marker ----------------------------------------------
Refresh-Path
$dotnet = Find-Exe 'dotnet' @("$env:ProgramFiles\dotnet\dotnet.exe")
$cmake = Find-Exe 'cmake' @("$env:ProgramFiles\CMake\bin\cmake.exe")
$nasm = Find-Exe 'nasm' @("$env:ProgramFiles\NASM\nasm.exe", "$env:LOCALAPPDATA\bin\NASM\nasm.exe")
$git = Find-Exe 'git' @("$env:ProgramFiles\Git\cmd\git.exe")
$missing = @()
if (-not ($dotnet -and (& $dotnet --list-sdks | Where-Object { $_ -match '^10\.' }))) { $missing += '.NET 10 SDK' }
if (-not (Find-VS)) { $missing += 'VS C++ tools' }
if (-not (Has-Win11Sdk)) { $missing += 'Windows 11 SDK' }
if (-not $cmake) { $missing += 'cmake' }
if (-not $nasm) { $missing += 'nasm' }
if (-not $git) { $missing += 'git' }
if ($missing.Count -gt 0) { throw ('still missing: ' + ($missing -join ', ')) }

$net10 = (& $dotnet --list-sdks | Where-Object { $_ -match '^10\.' } | Select-Object -Last 1)
$lines = @(
    "ready $(Get-Date -Format s)",
    "dotnet $net10",
    "vs $(Find-VS)",
    "rustup $((& $rustup --version 2>$null) | Select-Object -First 1)",
    "cmake $cmake",
    "nasm $nasm",
    "git $git"
)
Set-Content -Path $ready -Value $lines -Encoding ASCII
Say "toolchain ready: $ready"
$lines | ForEach-Object { Say "  $_" }
