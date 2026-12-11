<#
  Builds Watted: Watted.exe (self-contained), the portable .zip and the setup.exe installer.
  Missing tools (.NET 8 SDK, Inno Setup) are installed automatically into the -ToolsDir folder.

  Usage:
    powershell -ExecutionPolicy Bypass -File scripts\build.ps1
    powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -Version 1.2.0 -ToolsDir C:\Tools

  Code signing (optional) - provide ONE of the following (parameter or environment variable):
    -SignThumbprint <thumbprint>  certificate in the Windows store (e.g. Certum SimplySign)  WATTED_SIGN_THUMBPRINT
    -SignPfx <file.pfx>           certificate file + -SignPassword                          WATTED_SIGN_PFX / WATTED_SIGN_PASSWORD
  Without them the build works normally, the files are just not signed.
#>
param(
    [string]$Version = '',
    [string]$ToolsDir = $(if ($env:WATTED_TOOLS) { $env:WATTED_TOOLS } else { Join-Path $env:LOCALAPPDATA 'Programs' }),
    [switch]$SkipInstaller,
    [string]$SignThumbprint = $env:WATTED_SIGN_THUMBPRINT,
    [string]$SignPfx = $env:WATTED_SIGN_PFX,
    [string]$SignPassword = $env:WATTED_SIGN_PASSWORD,
    [string]$TimestampUrl = $(if ($env:WATTED_SIGN_TIMESTAMP) { $env:WATTED_SIGN_TIMESTAMP } else { 'http://time.certum.pl' })
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }   # faster Invoke-WebRequest
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

function Step($text) { Write-Host "`n==> $text" -ForegroundColor Cyan }

# ---------------------------------------------------------------- version
if (-not $Version) {
    [xml]$proj = Get-Content (Join-Path $root 'Watted.csproj')
    $Version = @($proj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
}
if (-not $Version) { $Version = '1.0.0' }
Write-Host "Watted $Version  (tools: $ToolsDir)"

# ---------------------------------------------------------------- .NET SDK
Step '.NET 8 SDK'
function Test-Sdk($exe) {
    try { return [bool](& $exe --list-sdks 2>$null | Select-String -Pattern '^(8|9|10)\.') } catch { return $false }
}
$dotnet = $null
$localDotnet = Join-Path $ToolsDir 'dotnet\dotnet.exe'
if (Test-Path $localDotnet) { if (Test-Sdk $localDotnet) { $dotnet = $localDotnet } }
if (-not $dotnet) {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd -and (Test-Sdk $cmd.Source)) { $dotnet = $cmd.Source }
}
if (-not $dotnet) {
    Write-Host "SDK not found - installing to $(Split-Path $localDotnet)"
    $installScript = Join-Path $env:TEMP 'dotnet-install.ps1'
    Invoke-WebRequest 'https://dot.net/v1/dotnet-install.ps1' -OutFile $installScript -UseBasicParsing
    & $installScript -Channel 8.0 -InstallDir (Split-Path $localDotnet) -NoPath
    $dotnet = $localDotnet
}
& $dotnet --version

# ---------------------------------------------------------------- publish
Step 'Building Watted.exe'
$publish = Join-Path $root 'build\publish'
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
& $dotnet publish (Join-Path $root 'Watted.csproj') -c Release -o $publish -nologo "-p:Version=$Version"
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

# ---------------------------------------------------------------- code signing
$signArgs = $null
$signtool = $null
if ($SignThumbprint -or $SignPfx) {
    Step 'Code signing'
    $kits = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
            Sort-Object FullName -Descending | Select-Object -First 1
    if ($kits) { $signtool = $kits.FullName }
    if (-not $signtool) {
        # signtool from Microsoft's official NuGet package (no need to install the whole Windows SDK)
        $stDir = Join-Path $ToolsDir 'SignTool'
        $signtool = Get-ChildItem (Join-Path $stDir '*\x64\signtool.exe') -Recurse -ErrorAction SilentlyContinue |
                    Select-Object -First 1 -ExpandProperty FullName
        if (-not $signtool) {
            Write-Host "Downloading signtool (Microsoft.Windows.SDK.BuildTools)..."
            $idx = Invoke-RestMethod 'https://api.nuget.org/v3-flatcontainer/microsoft.windows.sdk.buildtools/index.json'
            $ver = @($idx.versions | Where-Object { $_ -notmatch '-' })[-1]
            $pkg = Join-Path $env:TEMP "sdkbuildtools.$ver.zip"
            Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/microsoft.windows.sdk.buildtools/$ver/microsoft.windows.sdk.buildtools.$ver.nupkg" -OutFile $pkg -UseBasicParsing
            New-Item -ItemType Directory -Force -Path $stDir | Out-Null
            Expand-Archive $pkg -DestinationPath (Join-Path $stDir $ver) -Force
            $signtool = Get-ChildItem (Join-Path $stDir '*\x64\signtool.exe') -Recurse | Select-Object -First 1 -ExpandProperty FullName
        }
    }
    if (-not $signtool) { throw 'signtool.exe not found' }
    Write-Host "signtool: $signtool"

    $signArgs = @('sign', '/fd', 'sha256', '/tr', $TimestampUrl, '/td', 'sha256', '/d', 'Watted')
    if ($SignThumbprint) { $signArgs += @('/sha1', $SignThumbprint) }
    else {
        $signArgs += @('/f', $SignPfx)
        if ($SignPassword) { $signArgs += @('/p', $SignPassword) }
    }

    & $signtool @signArgs (Join-Path $publish 'Watted.exe')
    if ($LASTEXITCODE -ne 0) { throw "Signing Watted.exe failed ($LASTEXITCODE)" }
}

# ---------------------------------------------------------------- PawnIO
Step 'PawnIO driver'
$redist = Join-Path $root 'installer\redist'
New-Item -ItemType Directory -Force -Path $redist | Out-Null
$pawn = Join-Path $redist 'PawnIO_setup.exe'
if (-not (Test-Path $pawn)) {
    Invoke-WebRequest 'https://github.com/namazso/PawnIO.Setup/releases/latest/download/PawnIO_setup.exe' -OutFile $pawn -UseBasicParsing
}
$sig = Get-AuthenticodeSignature $pawn
Write-Host "Signature: $($sig.Status)  |  $($sig.SignerCertificate.Subject)"
Write-Host "Version: $((Get-Item $pawn).VersionInfo.ProductVersion)"
if ($sig.Status -ne 'Valid') { throw 'PawnIO_setup.exe does not have a valid digital signature' }

# ---------------------------------------------------------------- portable version
Step 'Portable version (.zip)'
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force -Path $dist | Out-Null
$zip = Join-Path $dist "Watted-$Version-portable.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
$staging = Join-Path $env:TEMP "watted-portable-$Version"
if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
$appDir = Join-Path $staging 'Watted'
New-Item -ItemType Directory -Path $appDir | Out-Null
Copy-Item (Join-Path $publish '*') $appDir -Recurse   # Watted.exe + native WPF libraries
Copy-Item $pawn $appDir   # the app installs it with one click, without downloading
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $appDir 'LICENSE.txt')
Copy-Item (Join-Path $root 'THIRD-PARTY-NOTICES.md') $appDir
Compress-Archive -Path $appDir -DestinationPath $zip -CompressionLevel Optimal
Remove-Item $staging -Recurse -Force
Write-Host $zip

if ($SkipInstaller) { return }

# ---------------------------------------------------------------- Inno Setup
Step 'Inno Setup'
$innoLocal = Join-Path $ToolsDir 'InnoSetup'
$candidates = @(
    (Join-Path $innoLocal 'ISCC.exe'),
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
)
$iscc = $candidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) {
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($cmd) { $iscc = $cmd.Source }
}
if (-not $iscc) {
    Write-Host "Inno Setup not found - installing to $innoLocal"
    $innoSetup = Join-Path $env:TEMP 'innosetup.exe'
    # Pinned version: installer\Watted.iss is written for Inno Setup 6
    Invoke-WebRequest 'https://github.com/jrsoftware/issrc/releases/download/is-6_7_4/innosetup-6.7.4.exe' -OutFile $innoSetup -UseBasicParsing
    $p = Start-Process $innoSetup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CURRENTUSER', "/DIR=`"$innoLocal`"" -Wait -PassThru
    if ($p.ExitCode -ne 0) { throw "Inno Setup installation failed ($($p.ExitCode))" }
    $iscc = Join-Path $innoLocal 'ISCC.exe'
}
Write-Host $iscc

Step 'Installer setup.exe'
$isccArgs = @("/DAppVersion=$Version")
if ($signArgs) {
    # Inno signs the installer and uninstaller with the same certificate ($q = quote, $f = file)
    $cmd = '$q' + $signtool + '$q ' + (($signArgs | ForEach-Object { if ($_ -match '\s') { '$q' + $_ + '$q' } else { $_ } }) -join ' ') + ' $f'
    $isccArgs += @('/DSign', "/Ssigntool=$cmd")
}
& $iscc @isccArgs (Join-Path $root 'installer\Watted.iss')
if ($LASTEXITCODE -ne 0) { throw "ISCC failed ($LASTEXITCODE)" }

Step 'Done'
Get-ChildItem $dist | ForEach-Object { '{0,-40} {1,8:N1} MB' -f $_.Name, ($_.Length / 1MB) }
