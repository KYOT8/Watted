<#
  Builds Watted: Watted.exe (self-contained), the modules, the portable .zip and the Watted-Setup.exe installer.
  The installer is Watted's own (installer\Setup, WPF on .NET Framework 4.7.2 that every Windows 10/11 has);
  scripts\pack packs the files into it (LZMS compression built into Windows). Only the .NET 8 SDK is needed -
  it is installed automatically into the -ToolsDir folder when missing.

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

# ---------------------------------------------------------------- modules
# Optional parts (Tests, Tools): separate .dll files in {app}\modules, chosen in the installer
# or downloaded later from the GitHub release (modules.json holds their size and SHA-256).
Step 'Modules'
$wattedDll = Join-Path $root 'bin\Release\net8.0-windows\win-x64\Watted.dll'
if (-not (Test-Path $wattedDll)) {
    $wattedDll = Get-ChildItem (Join-Path $root 'bin\Release') -Recurse -Filter 'Watted.dll' -ErrorAction SilentlyContinue |
                 Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $wattedDll) { throw 'Watted.dll not found after publish' }
$modOut = Join-Path $root 'build\modules'
if (Test-Path $modOut) { Remove-Item $modOut -Recurse -Force }
New-Item -ItemType Directory -Force -Path $modOut | Out-Null
# (own loop variable name: $proj above is typed [xml])
foreach ($moduleProject in Get-ChildItem (Join-Path $root 'modules') -Filter 'Watted.Module.*.csproj' -Recurse) {
    Write-Host $moduleProject.BaseName
    & $dotnet build $moduleProject.FullName -c Release -nologo "-p:Version=$Version" "-p:WattedDll=$wattedDll"
    if ($LASTEXITCODE -ne 0) { throw "Building $($moduleProject.Name) failed ($LASTEXITCODE)" }
    $moduleDll = Get-ChildItem (Join-Path $moduleProject.DirectoryName 'bin\Release') -Recurse -Filter "$($moduleProject.BaseName).dll" |
           Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $moduleDll) { throw "$($moduleProject.BaseName).dll not found" }
    # Kod skompilowany z góry (ReadyToRun, jak Watted.exe): pierwsze otwarcie zakładki modułu bez kompilowania w locie.
    # Gdyby się nie udało (np. brak pakietu kompilatora bez internetu), zostaje zwykła biblioteka - działa tak samo, tylko wolniej startuje.
    $r2rDir = Join-Path $root "build\r2r\$($moduleProject.BaseName)"
    if (Test-Path $r2rDir) { Remove-Item $r2rDir -Recurse -Force }
    & $dotnet publish $moduleProject.FullName -c Release -nologo -r win-x64 --self-contained false -o $r2rDir `
        -p:PublishReadyToRun=true "-p:Version=$Version" "-p:WattedDll=$wattedDll"
    $r2rDll = Join-Path $r2rDir "$($moduleProject.BaseName).dll"
    if ($LASTEXITCODE -eq 0 -and (Test-Path $r2rDll)) {
        Write-Host "  ReadyToRun: $([math]::Round((Get-Item $r2rDll).Length / 1KB)) KB"
        Copy-Item $r2rDll $modOut
    } else {
        Write-Warning "$($moduleProject.BaseName): ReadyToRun failed - using the plain build"
        Copy-Item $moduleDll.FullName $modOut
    }
}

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
    foreach ($m in Get-ChildItem $modOut -Filter '*.dll') {
        & $signtool @signArgs $m.FullName
        if ($LASTEXITCODE -ne 0) { throw "Signing $($m.Name) failed ($LASTEXITCODE)" }
    }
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
$pawnVersion = [string](Get-Item $pawn).VersionInfo.ProductVersion
Write-Host "Version: $pawnVersion"
if ($sig.Status -ne 'Valid') { throw 'PawnIO_setup.exe does not have a valid digital signature' }

# ---------------------------------------------------------------- release files for in-app module download
Step 'Module list (modules.json)'
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force -Path $dist | Out-Null
$entries = @()
foreach ($m in Get-ChildItem $modOut -Filter '*.dll') {
    $entries += [ordered]@{
        id     = ($m.BaseName -replace '^Watted\.Module\.', '').ToLowerInvariant()
        file   = $m.Name
        size   = $m.Length
        sha256 = (Get-FileHash $m.FullName -Algorithm SHA256).Hash
    }
    Copy-Item $m.FullName $dist -Force
}
$json = [ordered]@{ version = $Version; modules = $entries } | ConvertTo-Json -Depth 4
[IO.File]::WriteAllText((Join-Path $dist 'modules.json'), $json, (New-Object Text.UTF8Encoding $false))
$entries | ForEach-Object { '{0,-28} {1,10:N0} B  {2}' -f $_.file, $_.size, $_.sha256 }
Write-Host 'Upload modules.json and the module .dll files to the GitHub release together with the installer.'

# ---------------------------------------------------------------- portable version
Step 'Portable version (.zip)'
$zip = Join-Path $dist "Watted-$Version-portable.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
$staging = Join-Path $env:TEMP "watted-portable-$Version"
if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
$appDir = Join-Path $staging 'Watted'
New-Item -ItemType Directory -Path $appDir | Out-Null
Copy-Item (Join-Path $publish '*') $appDir -Recurse   # Watted.exe + native WPF libraries
Copy-Item $modOut (Join-Path $appDir 'modules') -Recurse   # all modules
Copy-Item $pawn $appDir   # the app installs it with one click, without downloading
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $appDir 'LICENSE.txt')
Copy-Item (Join-Path $root 'THIRD-PARTY-NOTICES.md') $appDir
Compress-Archive -Path $appDir -DestinationPath $zip -CompressionLevel Optimal
Remove-Item $staging -Recurse -Force
Write-Host $zip

if ($SkipInstaller) { return }

# ---------------------------------------------------------------- installer
# Everything the installer installs, packed into build\payload.bin (checked by unpacking it again)
Step 'Installer files (payload)'
$payload = Join-Path $root 'build\payload.bin'
$packArgs = @('--out', $payload, '--version', $Version, '--pawnio-version', $pawnVersion,
    '--dir', 'core', $publish,
    '--file', 'core', 'LICENSE.txt', (Join-Path $root 'LICENSE'),
    '--file', 'core', 'THIRD-PARTY-NOTICES.md', (Join-Path $root 'THIRD-PARTY-NOTICES.md'),
    '--file', 'pawnio', 'PawnIO_setup.exe', $pawn)
foreach ($m in Get-ChildItem $modOut -Filter '*.dll') {
    $id = ($m.BaseName -replace '^Watted\.Module\.', '').ToLowerInvariant()
    $packArgs += @('--file', $id, "modules\$($m.Name)", $m.FullName)
}
& $dotnet run --project (Join-Path $root 'scripts\pack\Watted.Pack.csproj') -c Release -- @packArgs
if ($LASTEXITCODE -ne 0) { throw "Packing the installer files failed ($LASTEXITCODE)" }

Step 'Installer (Watted-Setup.exe)'
$setupOut = Join-Path $root 'build\setup'
if (Test-Path $setupOut) { Remove-Item $setupOut -Recurse -Force }
& $dotnet build (Join-Path $root 'installer\Setup\Watted.Setup.csproj') -c Release -nologo -o $setupOut "-p:Version=$Version" "-p:Payload=$payload"
if ($LASTEXITCODE -ne 0) { throw "Building the installer failed ($LASTEXITCODE)" }
$setupExe = Join-Path $dist "Watted-Setup-$Version.exe"
Copy-Item (Join-Path $setupOut 'WattedSetup.exe') $setupExe -Force
if ($signArgs) {
    & $signtool @signArgs $setupExe
    if ($LASTEXITCODE -ne 0) { throw "Signing the installer failed ($LASTEXITCODE)" }
}
Write-Host $setupExe

Step 'Done'
Get-ChildItem $dist | ForEach-Object { '{0,-40} {1,8:N1} MB' -f $_.Name, ($_.Length / 1MB) }
