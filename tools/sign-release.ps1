param(
    [string]$Version = '',
    [string]$MinUpgradeFrom = '0.4.0',
    [string]$PackagePath = '',
    [string]$ReleaseNotes = '',
    [switch]$PreRelease,
    [string]$PrivateKeyPath = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$distDir = Join-Path $root 'dist'

if ([string]::IsNullOrWhiteSpace($PackagePath)) {
    $PackagePath = Join-Path $distDir 'MiManager-Setup.exe'
}
if (-not (Test-Path $PackagePath)) {
    throw "Installer package not found at $PackagePath"
}

if ([string]::IsNullOrWhiteSpace($PrivateKeyPath)) {
    $PrivateKeyPath = Join-Path $env:USERPROFILE '.mimanager-keys\release-signing-private.json'
}
if (-not (Test-Path $PrivateKeyPath)) {
    throw "Private signing key not found at $PrivateKeyPath"
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = (Get-Item $PackagePath).VersionInfo.ProductVersion
    if ([string]::IsNullOrWhiteSpace($Version)) { throw 'Could not detect Version from package. Pass -Version explicitly.' }
}

$sha256 = (Get-FileHash -Path $PackagePath -Algorithm SHA256).Hash.ToLowerInvariant()
$size = (Get-Item $PackagePath).Length

$manifest = [ordered]@{
    schemaVersion         = 1
    product               = 'Mi Manager'
    version               = $Version
    minUpgradeFromVersion = $MinUpgradeFrom
    packageFileName       = [System.IO.Path]::GetFileName($PackagePath)
    packageSha256         = $sha256
    packageSizeBytes      = $size
    isPreRelease          = [bool]$PreRelease
    releaseNotes          = $ReleaseNotes
    publishedAtUtc        = [DateTimeOffset]::UtcNow.ToString('O')
    migrations            = @()
}

$manifestJson = $manifest | ConvertTo-Json -Depth 6
$manifestPath = Join-Path $distDir 'update-manifest.json'
$sigPath      = Join-Path $distDir 'update-manifest.sig'
$utf8NoBom    = [System.Text.UTF8Encoding]::new($false)
$manifestBytes = $utf8NoBom.GetBytes($manifestJson)
[System.IO.File]::WriteAllBytes($manifestPath, $manifestBytes)

$privData = Get-Content -Path $PrivateKeyPath -Raw | ConvertFrom-Json
$params = New-Object System.Security.Cryptography.ECParameters
$params.Curve = [System.Security.Cryptography.ECCurve+NamedCurves]::nistP256
$q = New-Object System.Security.Cryptography.ECPoint
$q.X = [Convert]::FromBase64String($privData.x)
$q.Y = [Convert]::FromBase64String($privData.y)
$params.Q = $q
$params.D = [Convert]::FromBase64String($privData.d)

$ecdsa = [System.Security.Cryptography.ECDsa]::Create($params)
try {
    $sigBytes = $ecdsa.SignData($manifestBytes, [System.Security.Cryptography.HashAlgorithmName]::SHA256)
    $sigB64 = [Convert]::ToBase64String($sigBytes)
    [System.IO.File]::WriteAllText($sigPath, $sigB64, $utf8NoBom)
} finally {
    $ecdsa.Dispose()
}

Write-Host "Signed release v$Version!" -ForegroundColor Green
Write-Host "  Package : $PackagePath ($sha256)"
Write-Host "  Manifest: $manifestPath"
Write-Host "  Sig     : $sigPath"
