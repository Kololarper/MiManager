param(
    [switch]$SkipAppPublish,
    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root

try {
    $publishDir = Join-Path $root 'publish\win-x64'
    $payloadDir = Join-Path $root 'src\MiManager.Installer\Payload'
    $distDir    = Join-Path $root 'dist'
    $runtimeExe = Join-Path $payloadDir 'dotnet-runtime-8-win-x64.exe'
    $payloadZip = Join-Path $payloadDir 'payload.zip'
    $manifestPath = Join-Path $payloadDir 'payload-manifest.json'

    New-Item -ItemType Directory -Force -Path $payloadDir | Out-Null
    New-Item -ItemType Directory -Force -Path $distDir | Out-Null

    if (-not $SkipAppPublish) {
        Write-Host '[1/5] Publishing Mi Manager GUI & Hardware Daemon (Release x64)...' -ForegroundColor Cyan
        if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
        dotnet publish 'src\MiManager.WinUI\MiManager.WinUI.csproj' -c Release -r win-x64 -o $publishDir --no-self-contained
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish for Mi Manager GUI failed with exit code $LASTEXITCODE" }
        dotnet publish 'src\MiManager.Hardware\MiManager.Hardware.csproj' -c Release -r win-x64 -o $publishDir --no-self-contained
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish for Mi Hardware Service failed with exit code $LASTEXITCODE" }
    } else {
        Write-Host '[1/5] Using existing publish\win-x64 payload...' -ForegroundColor Cyan
    }

    $exePath = Join-Path $publishDir 'MiManager.exe'
    $hwExePath = Join-Path $publishDir 'MiHardwareService.exe'
    if (-not (Test-Path $exePath)) { throw "MiManager.exe not found in $publishDir" }
    if (-not (Test-Path $hwExePath)) { throw "MiHardwareService.exe not found in $publishDir" }
    if (-not (Test-Path $runtimeExe)) { throw "Bundled .NET 8 Runtime installer not found at $runtimeExe" }

    $sig = Get-AuthenticodeSignature $runtimeExe
    if ($sig.Status -ne 'Valid') {
        throw "Bundled runtime failed Authenticode check: $($sig.Status)"
    }

    $appVersion = (Get-Item $exePath).VersionInfo.ProductVersion
    if (-not [string]::IsNullOrWhiteSpace($appVersion)) { $appVersion = $appVersion.Split('+')[0] }
    if ([string]::IsNullOrWhiteSpace($appVersion)) { $appVersion = '0.11.7' }

    Write-Host '[2/5] Packing payload.zip (excluding *.pdb)...' -ForegroundColor Cyan
    if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }

    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem

    $files = Get-ChildItem -Path $publishDir -Recurse -File | Where-Object { $_.Extension -ne '.pdb' }
    [long]$uncompressedBytes = 0
    $fileCount = 0

    $fs = [System.IO.File]::Open($payloadZip, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write)
    try {
        $archive = New-Object System.IO.Compression.ZipArchive($fs, [System.IO.Compression.ZipArchiveMode]::Create)
        try {
            $baseLen = $publishDir.TrimEnd('\', '/').Length + 1
            foreach ($f in $files) {
                $rel = $f.FullName.Substring($baseLen).Replace('\', '/')
                [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                    $archive, $f.FullName, $rel, [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
                $uncompressedBytes += $f.Length
                $fileCount++
            }
        } finally {
            $archive.Dispose()
        }
    } finally {
        $fs.Dispose()
    }

    $payloadHash = (Get-FileHash -Path $payloadZip -Algorithm SHA256).Hash.ToLowerInvariant()
    $runtimeHash = (Get-FileHash -Path $runtimeExe -Algorithm SHA256).Hash.ToLowerInvariant()
    $runtimeSize = (Get-Item $runtimeExe).Length

    Write-Host '[3/5] Writing payload-manifest.json...' -ForegroundColor Cyan
    $manifest = [ordered]@{
        manifestVersion        = 1
        productName            = 'Mi Manager'
        publisher              = 'Mi Manager Contributors (based on Oksion/XiControl)'
        appVersion             = $appVersion
        minUpgradeFromVersion  = '0.4.0'
        supportedConfigSchemaVersion = 1
        payloadFileName        = 'payload.zip'
        payloadSha256          = $payloadHash
        payloadUncompressedBytes = $uncompressedBytes
        payloadFileCount       = $fileCount
        dotnetRuntimeFileName  = 'dotnet-runtime-8-win-x64.exe'
        dotnetRuntimeSha256    = $runtimeHash
        dotnetRuntimeSizeBytes = $runtimeSize
        dotnetRuntimeMinVersion = '8.0.0'
        windowsAppSdkMode      = 'BundledSelfContained'
        vcRedistMode           = 'NotRequired'
        components             = @(
            [ordered]@{
                id = 'gui'
                displayName = 'Mi Manager Desktop App'
                kind = 'DesktopGui'
                relativeExecutable = 'MiManager.exe'
                launchArguments = '--show'
                requiresElevation = $false
                startupRegistration = 'StartMenuShortcut'
                startupTargetName = 'Mi Manager.lnk'
                enabledByDefault = $true
            },
            [ordered]@{
                id = 'mmhp'
                displayName = 'Mi Hardware Service'
                kind = 'HardwareScheduledTask'
                relativeExecutable = 'MiHardwareService.exe'
                launchArguments = ''
                requiresElevation = $true
                startupRegistration = 'ScheduledTask'
                startupTargetName = 'MiManager_MMHP_{UserSid}'
                enabledByDefault = $false
            }
        )
    }
    $manifestJson = $manifest | ConvertTo-Json -Depth 5
    [System.IO.File]::WriteAllText($manifestPath, $manifestJson, [System.Text.UTF8Encoding]::new($false))

    Write-Host '[4/5] Publishing MiManager-Setup.exe (Release win-x64 single-file)...' -ForegroundColor Cyan
    $installerPublish = Join-Path $root 'publish\installer-win-x64'
    if (Test-Path $installerPublish) { Remove-Item $installerPublish -Recurse -Force }

    $pubArgs = @('publish', 'src\MiManager.Installer\MiManager.Installer.csproj', '-c', 'Release', '-r', 'win-x64', '-o', $installerPublish)
    if ($NoRestore) { $pubArgs += '--no-restore' }
    & dotnet @pubArgs
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish for MiManager.Installer failed with exit code $LASTEXITCODE" }

    $builtExe = Join-Path $installerPublish 'MiManager-Setup.exe'
    if (-not (Test-Path $builtExe)) { throw "Expected installer executable not found at $builtExe" }

    Write-Host '[5/5] Copying final standalone installer to dist\MiManager-Setup.exe...' -ForegroundColor Cyan
    $finalExe = Join-Path $distDir 'MiManager-Setup.exe'
    Copy-Item -Path $builtExe -Destination $finalExe -Force

    $finalSizeMb = [math]::Round((Get-Item $finalExe).Length / 1MB, 2)
    $zipSizeMb = [math]::Round((Get-Item $payloadZip).Length / 1MB, 2)
    Write-Host "Done! Built $finalExe ($finalSizeMb MB; payload.zip=$zipSizeMb MB across $fileCount files)." -ForegroundColor Green
} finally {
    Pop-Location
}
