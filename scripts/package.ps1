<#
.SYNOPSIS
  Builds a NetKitty release for win-x64: NetKitty-Setup.exe, NetKitty-Portable.exe and the
  Velopack update packages (and, with -Msix, a self-signed MSIX).

.DESCRIPTION
  1. dotnet publish src\NetKitty.App: Release, win-x64, self-contained (.NET and the
     Windows App SDK inside), version -Version, into artifacts\publish.
  2. vpk pack (Velopack, the local dotnet tool in .config\dotnet-tools.json) into
     -ReleasesDir: NetKitty.App-<version>-full.nupkg, a delta from the previous full
     package if that is in -ReleasesDir, releases.win.json, and the Setup exe, copied to
     artifacts\NetKitty-Setup.exe. Setup installs per user, without admin rights, to
     %LOCALAPPDATA%\NetKitty.App, with Start menu and desktop shortcuts and an entry in
     Apps & features.
  3. artifacts\NetKitty-Portable.exe: the Native AOT launcher (src\NetKitty.Portable) with
     the publish folder appended. See docs\updates.md.
  4. -Msix: artifacts\NetKitty.msix from packaging\msix\AppxManifest.xml, signed with a
     self-signed certificate, and artifacts\NetKitty.cer to trust it. Pass
     -CertPfx/-CertPassword to reuse a certificate; otherwise one is made for the run in
     artifacts\msix-cert and removed from the certificate store again.

  The feed is not signed here: scripts/publish-windows.sh signs it on the Mac, where the key
  is. Needs setup-pc.ps1 and build-core.ps1 first (Vendor\native\netkitty_ffi.dll), and the
  VS C++ tools for the launcher. Windows PowerShell 5.1.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts\package.ps1 -Version 1.0.1
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts\package.ps1 -Msix
#>
[CmdletBinding()]
param(
    [string]$Version,
    [string]$Configuration = 'Release',
    [string]$ReleasesDir,
    [switch]$Msix,
    [string]$CertPfx,
    [string]$CertPassword,
    [string]$Publisher = 'CN=NetKitty Dev',
    [switch]$SkipPublish
)
$ErrorActionPreference = 'Continue'
$ProgressPreference = 'SilentlyContinue'
$Root = Split-Path -Parent $PSScriptRoot
$Artifacts = Join-Path $Root 'artifacts'
$Publish = Join-Path $Artifacts 'publish'
$App = Join-Path $Root 'src\NetKitty.App\NetKitty.App.csproj'
$Launcher = Join-Path $Root 'src\NetKitty.Portable\NetKitty.Portable.csproj'
if (-not $ReleasesDir) { $ReleasesDir = Join-Path $Artifacts 'releases' }
$PackId = 'NetKitty.App'

function Say($m) { Write-Host "[package] $m" }
function Fail($m) { Write-Host "[package] $m" -ForegroundColor Red; exit 1 }
function Show { process { if ($_ -is [Management.Automation.ErrorRecord]) { $_.Exception.Message } else { "$_" } } }

$dll = Join-Path $Root 'Vendor\native\netkitty_ffi.dll'
if (-not (Test-Path $dll)) { Fail 'no Vendor\native\netkitty_ffi.dll; run scripts\build-core.ps1 first' }
if (-not $Version) {
    $Version = ([xml](Get-Content $App -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') { Fail "version '$Version' is not major.minor.patch" }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
New-Item -ItemType Directory -Force $Artifacts, $ReleasesDir | Out-Null

# --- 1. Publish ---------------------------------------------------------------------------
if (-not $SkipPublish) {
    if (Test-Path $Publish) { Remove-Item -Recurse -Force $Publish }
    Say "dotnet publish $Configuration win-x64 self-contained, version $Version"
    & dotnet publish $App -c $Configuration -r win-x64 --self-contained true -p:Platform=x64 `
        -p:WindowsAppSDKSelfContained=true -p:PublishReadyToRun=false -p:Version=$Version -o $Publish 2>&1 | Show | Out-Host
    if ($LASTEXITCODE -ne 0) { Fail "dotnet publish failed ($LASTEXITCODE)" }
}
# dotnet publish of an unpackaged WinUI app leaves out the app's resource index
# (NetKitty.pri) and compiled XAML (*.xbf), without which it dies at start with
# 0xC000027B. Take them from the build output that publish has just made.
$built = Get-ChildItem (Join-Path $Root "src\NetKitty.App\bin\x64\$Configuration") -Directory -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -like 'net*-windows*' } | ForEach-Object { Join-Path $_.FullName 'win-x64' } |
    Where-Object { Test-Path (Join-Path $_ 'NetKitty.pri') } | Select-Object -First 1
if (-not $built) { Fail 'no build output with NetKitty.pri next to the publish' }
Get-ChildItem $built -Recurse -File -Include *.pri, *.xbf | ForEach-Object {
    $rel = $_.FullName.Substring($built.Length).TrimStart('\')
    $dest = Join-Path $Publish $rel
    if (-not (Test-Path $dest)) {
        New-Item -ItemType Directory -Force (Split-Path -Parent $dest) | Out-Null
        Copy-Item $_.FullName $dest
        Say "added $rel"
    }
}
foreach ($f in 'NetKitty.exe', 'netkitty_ffi.dll', 'NetKitty.pri', 'Velopack.dll') {
    if (-not (Test-Path (Join-Path $Publish $f))) { Fail "$f is missing from $Publish" }
}
$exeVersion = (Get-Item (Join-Path $Publish 'NetKitty.exe')).VersionInfo.ProductVersion -replace '\+.*$', ''
if ($exeVersion -ne $Version) { Fail "NetKitty.exe says $exeVersion, not $Version" }
Get-ChildItem $Publish -Recurse -Include *.pdb | Remove-Item -Force

# --- 2. Velopack: Setup, full and delta packages, the feed --------------------------------
Push-Location $Root
& dotnet tool restore 2>&1 | Show | Out-Host
if ($LASTEXITCODE -ne 0) { Pop-Location; Fail 'dotnet tool restore (vpk) failed' }
Say "vpk pack $PackId $Version into $ReleasesDir"
& dotnet vpk pack --packId $PackId --packVersion $Version --packDir $Publish --mainExe NetKitty.exe `
    --packTitle NetKitty --packAuthors NetKitty --icon (Join-Path $Root 'src\NetKitty.App\Assets\NetKitty.ico') `
    --runtime win-x64 --channel win --outputDir $ReleasesDir --noPortable --shortcuts 'Desktop,StartMenuRoot' 2>&1 | Show | Out-Host
$packed = $LASTEXITCODE
Pop-Location
if ($packed -ne 0) { Fail "vpk pack failed ($packed)" }
$setup = Join-Path $ReleasesDir "$PackId-win-Setup.exe"
foreach ($f in "$PackId-$Version-full.nupkg", 'releases.win.json', "$PackId-win-Setup.exe") {
    if (-not (Test-Path (Join-Path $ReleasesDir $f))) { Fail "vpk made no $f" }
}
Copy-Item $setup (Join-Path $Artifacts 'NetKitty-Setup.exe') -Force
Say ("setup: artifacts\NetKitty-Setup.exe ({0:N1} MB)" -f ((Get-Item $setup).Length / 1MB))

# --- 3. Portable exe ----------------------------------------------------------------------
$launcherOut = Join-Path $Artifacts 'launcher'
if (Test-Path $launcherOut) { Remove-Item -Recurse -Force $launcherOut }
Say 'dotnet publish the portable launcher (Native AOT)'
& dotnet publish $Launcher -c $Configuration -p:Version=$Version -o $launcherOut 2>&1 | Show | Out-Host
if ($LASTEXITCODE -ne 0) { Fail "launcher publish failed ($LASTEXITCODE)" }
$launcherExe = Join-Path $launcherOut 'NetKitty-Portable.exe'
$portable = Join-Path $Artifacts 'NetKitty-Portable.exe'
if (Test-Path $portable) { Remove-Item -Force $portable }
# A GUI exe: Start-Process -Wait is what waits for it.
$p = Start-Process -FilePath $launcherExe -ArgumentList @('--nk-pack', "`"$launcherExe`"", "`"$Publish`"", $Version, "`"$portable`"") -Wait -PassThru -WindowStyle Hidden
if ($p.ExitCode -ne 0 -or -not (Test-Path $portable)) {
    $why = if (Test-Path "$portable.error.txt") { Get-Content "$portable.error.txt" -Raw } else { "exit $($p.ExitCode)" }
    Fail "packing the portable exe failed: $why"
}
Say ("portable: artifacts\NetKitty-Portable.exe ({0:N1} MB)" -f ((Get-Item $portable).Length / 1MB))

# --- 4. MSIX (optional) -------------------------------------------------------------------
if ($Msix) {
    $kits = "${env:ProgramFiles(x86)}\Windows Kits\10\bin"
    $sdkBin = Get-ChildItem $kits -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^10\.' } |
        Sort-Object { [version]$_.Name } -Descending | ForEach-Object { Join-Path $_.FullName 'x64' } |
        Where-Object { Test-Path (Join-Path $_ 'makeappx.exe') } | Select-Object -First 1
    if (-not $sdkBin) { Fail 'makeappx.exe not found in the Windows SDK' }
    $makeappx = Join-Path $sdkBin 'makeappx.exe'
    $signtool = Join-Path $sdkBin 'signtool.exe'

    $layout = Join-Path $Artifacts 'msix-layout'
    if (Test-Path $layout) { Remove-Item -Recurse -Force $layout }
    New-Item -ItemType Directory -Force $layout | Out-Null
    Copy-Item (Join-Path $Publish '*') $layout -Recurse -Force
    New-Item -ItemType Directory -Force (Join-Path $layout 'Assets') | Out-Null

    # Logos from the app icon.
    Add-Type -AssemblyName System.Drawing
    $icon = [Drawing.Image]::FromFile((Join-Path $Root 'src\NetKitty.App\Assets\NetKitty.png'))
    try {
        foreach ($l in @(@('Square150x150Logo', 150), @('Square44x44Logo', 44), @('StoreLogo', 50))) {
            $bmp = New-Object Drawing.Bitmap($l[1], $l[1])
            $g = [Drawing.Graphics]::FromImage($bmp)
            $g.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $g.DrawImage($icon, 0, 0, $l[1], $l[1])
            $g.Dispose()
            $bmp.Save((Join-Path $layout "Assets\$($l[0]).png"), [Drawing.Imaging.ImageFormat]::Png)
            $bmp.Dispose()
        }
    } finally { $icon.Dispose() }

    $msixVersion = "$Version.0"
    $manifest = Get-Content (Join-Path $Root 'packaging\msix\AppxManifest.xml') -Raw
    $manifest = $manifest.Replace('$VERSION$', $msixVersion).Replace('$PUBLISHER$', $Publisher)
    [IO.File]::WriteAllText((Join-Path $layout 'AppxManifest.xml'), $manifest, (New-Object Text.UTF8Encoding($false)))

    $msixPath = Join-Path $Artifacts 'NetKitty.msix'
    & $makeappx pack /o /d $layout /p $msixPath 2>&1 | Show | Out-Host
    if ($LASTEXITCODE -ne 0) { Fail "makeappx failed ($LASTEXITCODE)" }

    # The certificate: given, or made for this run and taken out of the store again.
    $cer = Join-Path $Artifacts 'NetKitty.cer'
    if (-not $CertPfx) {
        $certDir = Join-Path $Artifacts 'msix-cert'
        New-Item -ItemType Directory -Force $certDir | Out-Null
        $CertPfx = Join-Path $certDir 'NetKitty.pfx'
        $CertPassword = [Guid]::NewGuid().ToString('N')
        $cert = New-SelfSignedCertificate -Type Custom -Subject $Publisher -KeyUsage DigitalSignature `
            -FriendlyName 'NetKitty MSIX (self-signed)' -CertStoreLocation 'Cert:\CurrentUser\My' `
            -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}') -NotAfter (Get-Date).AddYears(2)
        $secure = ConvertTo-SecureString $CertPassword -AsPlainText -Force
        Export-PfxCertificate -Cert $cert -FilePath $CertPfx -Password $secure | Out-Null
        Export-Certificate -Cert $cert -FilePath $cer | Out-Null
        Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)" -Force
        Set-Content -Path (Join-Path $certDir 'password.txt') -Value $CertPassword -Encoding ASCII
        Say "self-signed certificate: $CertPfx (password in password.txt next to it; keep both out of git)"
    } else {
        $pfx = New-Object Security.Cryptography.X509Certificates.X509Certificate2($CertPfx, $CertPassword)
        [IO.File]::WriteAllBytes($cer, $pfx.Export([Security.Cryptography.X509Certificates.X509ContentType]::Cert))
    }
    & $signtool sign /fd SHA256 /f $CertPfx /p $CertPassword $msixPath 2>&1 | Show | Out-Host
    if ($LASTEXITCODE -ne 0) { Fail "signtool failed ($LASTEXITCODE)" }
    Say "msix: $msixPath, certificate to trust: $cer"
}
Say "done: NetKitty $Version"
