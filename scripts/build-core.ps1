<#
.SYNOPSIS
  Builds netkitty-ffi for x86_64-pc-windows-msvc and puts netkitty_ffi.dll in Vendor\native.

.DESCRIPTION
  The Windows counterpart of scripts/build-core.sh. The C# bindings are the same on every OS
  and stay generated on the Mac by build-core.sh; -Bindings regenerates them here too, when
  uniffi-bindgen-cs 0.12.1 is installed on this PC.

  The DLL must come from the core commit the bindings were generated from (CORE_COMMIT),
  or every call fails its checksum check. The script warns when they differ.

  Needs setup-pc.ps1 first. cmake and nasm are found in their install folders, so they need
  not be on the system PATH. Windows PowerShell 5.1.

.PARAMETER CoreDir
  The netkitty-core checkout. Default: $env:NETKITTY_CORE_DIR, then ..\netkitty-core next to
  this repo, then C:\nk\core.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build-core.ps1 -CoreDir C:\nk\core
#>
[CmdletBinding()]
param(
    [string]$CoreDir,
    [switch]$Bindings,
    [switch]$DebugBuild
)
$ErrorActionPreference = 'Continue'
$Root = Split-Path -Parent $PSScriptRoot
$Target = 'x86_64-pc-windows-msvc'

function Fail($m) { Write-Host "[build-core] $m" -ForegroundColor Red; exit 1 }
function Say($m) { Write-Host "[build-core] $m" }
# Windows PowerShell 5.1 wraps a native tool's stderr lines (cargo's progress) in error
# records; print them as plain text.
function Show { process { if ($_ -is [Management.Automation.ErrorRecord]) { $_.Exception.Message } else { "$_" } } }

if (-not $CoreDir) {
    if ($env:NETKITTY_CORE_DIR) { $CoreDir = $env:NETKITTY_CORE_DIR }
    elseif (Test-Path (Join-Path $Root '..\netkitty-core\Cargo.toml')) { $CoreDir = Join-Path $Root '..\netkitty-core' }
    else { $CoreDir = 'C:\nk\core' }
}
$CoreDir = (Resolve-Path $CoreDir).Path
if (-not (Test-Path (Join-Path $CoreDir 'Cargo.toml'))) { Fail "no netkitty-core at $CoreDir" }

# Tools that may not be on PATH: cargo, cmake and nasm (aws-lc-sys), git.
$extra = @("$env:USERPROFILE\.cargo\bin", "$env:ProgramFiles\CMake\bin", "$env:ProgramFiles\NASM",
    "$env:LOCALAPPDATA\bin\NASM", "$env:ProgramFiles\Git\cmd") | Where-Object { Test-Path $_ }
$env:Path = (($extra + @($env:Path)) -join ';')
foreach ($tool in 'cargo', 'rustup', 'cmake', 'nasm') {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { Fail "$tool not found; run scripts\setup-pc.ps1" }
}

# The core pins its compiler in rust-toolchain.toml; make sure it and the target are there.
$toolchainFile = Join-Path $CoreDir 'rust-toolchain.toml'
if (Test-Path $toolchainFile) {
    $channel = (Select-String -Path $toolchainFile -Pattern '^\s*channel\s*=\s*"([^"]+)"').Matches |
        Select-Object -First 1 | ForEach-Object { $_.Groups[1].Value }
    if ($channel) {
        Say "toolchain $channel"
        & rustup toolchain install $channel --profile minimal --target $Target --no-self-update 2>&1 | Show | Out-Host
        if ($LASTEXITCODE -ne 0) { Fail "rustup could not install $channel" }
    }
}

$profileName = if ($DebugBuild) { 'debug' } else { 'release' }
$cargoArgs = @('build', '-p', 'netkitty-ffi', '--lib', '--target', $Target)
if (-not $DebugBuild) { $cargoArgs += '--release' }
Say ("cargo " + ($cargoArgs -join ' '))
Push-Location $CoreDir
try {
    & cargo @cargoArgs 2>&1 | Show | Out-Host
    $code = $LASTEXITCODE
} finally { Pop-Location }
if ($code -ne 0) { Fail "cargo build failed ($code)" }

$dll = Join-Path $CoreDir "target\$Target\$profileName\netkitty_ffi.dll"
if (-not (Test-Path $dll)) { Fail "no DLL at $dll" }
$native = Join-Path $Root 'Vendor\native'
New-Item -ItemType Directory -Force $native | Out-Null
Copy-Item $dll $native -Force
$pdb = [IO.Path]::ChangeExtension($dll, '.pdb')
if (Test-Path $pdb) { Copy-Item $pdb $native -Force }
Say "copied $dll -> $native"

$head = (& git -C $CoreDir rev-parse HEAD 2>$null)
if ($Bindings) {
    $bindgen = if ($env:UNIFFI_BINDGEN_CS) { $env:UNIFFI_BINDGEN_CS } else { 'uniffi-bindgen-cs' }
    if (-not (Get-Command $bindgen -ErrorAction SilentlyContinue)) {
        Fail "$bindgen not found. Bindings are normally generated on the Mac by scripts/build-core.sh"
    }
    $ffiDir = Join-Path $Root 'src\NetKitty.Core\Ffi'
    Push-Location $CoreDir
    try { & $bindgen --library $dll --config (Join-Path $Root 'uniffi.toml') --out-dir $ffiDir 2>&1 | Show | Out-Host }
    finally { Pop-Location }
    if ($LASTEXITCODE -ne 0) { Fail 'binding generation failed' }
    # Same fix as build-core.sh: `= string.Empty` is not a constant default in C#.
    $cs = Join-Path $ffiDir 'netkitty_ffi.cs'
    $text = [IO.File]::ReadAllText($cs)
    $text = [Text.RegularExpressions.Regex]::Replace($text, ' = string\.Empty(\r?)$', ' = ""$1', 'Multiline')
    [IO.File]::WriteAllText($cs, $text, (New-Object Text.UTF8Encoding($false)))
    if ($head) { Set-Content -Path (Join-Path $Root 'CORE_COMMIT') -Value $head -Encoding ASCII -NoNewline }
    Say 'bindings regenerated'
} else {
    $pinned = Join-Path $Root 'CORE_COMMIT'
    if ($head -and (Test-Path $pinned)) {
        $want = (Get-Content $pinned -Raw).Trim()
        if ($want -ne $head) {
            Write-Host "[build-core] WARNING: core is at $($head.Substring(0,7)) but the bindings are from $($want.Substring(0,7)). Calls will fail their checksums unless the API is unchanged." -ForegroundColor Yellow
        }
    }
}
Say 'done'
