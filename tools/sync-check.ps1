param(
    [switch]$FetchUpstream
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$upstreamDir = Join-Path $repoRoot "upstream"

if ($FetchUpstream) {
    Write-Host "Fetching latest commits in upstream submodule..." -ForegroundColor Cyan
    Push-Location $upstreamDir
    try {
        $oldHead = git rev-parse HEAD
        git fetch origin main
        $newHead = git rev-parse origin/main
        Write-Host "Current upstream commit: $oldHead"
        Write-Host "Latest origin/main:      $newHead"
        if ($oldHead -ne $newHead) {
            Write-Host "`n--- Changed UI Contract & Config Files ---" -ForegroundColor Yellow
            git diff --stat "$oldHead..$newHead" -- src/Config/AppConfig.cs src/Ui/AppController.cs src/Ui/SettingsActions.cs src/Localization/lang/en.json src/SystemIntegration/IAppTimer.cs src/SystemIntegration/IPowerEvents.cs
        } else {
            Write-Host "Upstream is already at the latest commit." -ForegroundColor Green
        }
    } finally {
        Pop-Location
    }
}

Write-Host "`n--- Checking Spanish (es.json) and French (fr.json) Key Parity ---" -ForegroundColor Cyan
$enPath = Join-Path $upstreamDir "src\Localization\lang\en.json"
$esPath = Join-Path $repoRoot "src\XiControl.Core\Localization\lang\es.json"
$frPath = Join-Path $repoRoot "src\XiControl.Core\Localization\lang\fr.json"

$en = Get-Content $enPath -Raw | ConvertFrom-Json
$es = Get-Content $esPath -Raw | ConvertFrom-Json
$fr = Get-Content $frPath -Raw | ConvertFrom-Json

$enKeys = @($en.PSObject.Properties.Name)
$esKeys = @($es.PSObject.Properties.Name)
$frKeys = @($fr.PSObject.Properties.Name)

$missingEs = @(Compare-Object $enKeys $esKeys | Where-Object SideIndicator -eq '<=' | Select-Object -ExpandProperty InputObject)
$extraEs   = @(Compare-Object $enKeys $esKeys | Where-Object SideIndicator -eq '=>' | Select-Object -ExpandProperty InputObject)
$missingFr = @(Compare-Object $enKeys $frKeys | Where-Object SideIndicator -eq '<=' | Select-Object -ExpandProperty InputObject)
$extraFr   = @(Compare-Object $enKeys $frKeys | Where-Object SideIndicator -eq '=>' | Select-Object -ExpandProperty InputObject)

Write-Host "EN keys: $($enKeys.Count) | ES keys: $($esKeys.Count) | FR keys: $($frKeys.Count)"

if ($missingEs.Count -eq 0 -and $extraEs.Count -eq 0 -and $missingFr.Count -eq 0 -and $extraFr.Count -eq 0) {
    Write-Host "All 5 languages are in 100% key parity!" -ForegroundColor Green
} else {
    if ($missingEs.Count -gt 0) { Write-Host "Missing in ES: $($missingEs -join ', ')" -ForegroundColor Red }
    if ($extraEs.Count -gt 0)   { Write-Host "Obsolete in ES: $($extraEs -join ', ')" -ForegroundColor Yellow }
    if ($missingFr.Count -gt 0) { Write-Host "Missing in FR: $($missingFr -join ', ')" -ForegroundColor Red }
    if ($extraFr.Count -gt 0)   { Write-Host "Obsolete in FR: $($extraFr -join ', ')" -ForegroundColor Yellow }
}
