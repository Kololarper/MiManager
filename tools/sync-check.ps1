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

function Get-Placeholders([string]$s) {
    $matches = [regex]::Matches($s, '\{(\d+)\}')
    $nums = @($matches | ForEach-Object { [int]$_.Groups[1].Value } | Sort-Object -Unique)
    return ($nums -join ',')
}

function Test-LangFolder([string]$Label, [string]$BasePath, [string[]]$TargetPaths) {
    $base = Get-Content $BasePath -Raw -Encoding UTF8 | ConvertFrom-Json
    $baseKeys = @($base.PSObject.Properties.Name | Where-Object { -not $_.StartsWith('_') })
    $baseSet = [System.Collections.Generic.HashSet[string]]::new([string[]]$baseKeys)
    $failed = 0

    Write-Host "`n--- Checking $Label Parity ($($TargetPaths.Count) files, base=$($baseKeys.Count) keys) ---" -ForegroundColor Cyan
    foreach ($p in ($TargetPaths | Sort-Object)) {
        $name = [System.IO.Path]::GetFileNameWithoutExtension($p)
        $obj = Get-Content $p -Raw -Encoding UTF8 | ConvertFrom-Json
        $keys = @($obj.PSObject.Properties.Name | Where-Object { -not $_.StartsWith('_') })
        $keySet = [System.Collections.Generic.HashSet[string]]::new([string[]]$keys)

        $missing = @($baseKeys | Where-Object { -not $keySet.Contains($_) })
        $extra = @($keys | Where-Object { -not $baseSet.Contains($_) })
        $cultureMismatch = ($obj._culture -ne $name)
        $empty = @($keys | Where-Object { [string]::IsNullOrWhiteSpace([string]$obj.$_) })
        $phBad = @()
        foreach ($k in $baseKeys) {
            if (-not $keySet.Contains($k)) { continue }
            $expPh = Get-Placeholders ([string]$base.$k)
            $gotPh = Get-Placeholders ([string]$obj.$k)
            if ($expPh -ne $gotPh) { $phBad += "$k ({$expPh} vs {$gotPh})" }
        }

        if ($missing.Count -eq 0 -and $extra.Count -eq 0 -and -not $cultureMismatch -and $empty.Count -eq 0 -and $phBad.Count -eq 0) {
            Write-Host "  OK   $($name.PadRight(8)) ($($keys.Count) keys)" -ForegroundColor Green
        } else {
            $failed++
            Write-Host "  FAIL $name" -ForegroundColor Red
            if ($cultureMismatch) { Write-Host "       _culture='$($obj._culture)' != '$name'" -ForegroundColor Red }
            if ($missing.Count -gt 0) { Write-Host "       Missing ($($missing.Count)): $(($missing | Select-Object -First 8) -join ', ')" -ForegroundColor Red }
            if ($extra.Count -gt 0)   { Write-Host "       Extra ($($extra.Count)): $(($extra | Select-Object -First 8) -join ', ')" -ForegroundColor Yellow }
            if ($empty.Count -gt 0)   { Write-Host "       Empty ($($empty.Count)): $(($empty | Select-Object -First 8) -join ', ')" -ForegroundColor Red }
            if ($phBad.Count -gt 0)   { Write-Host "       Placeholders ($($phBad.Count)): $(($phBad | Select-Object -First 5) -join '; ')" -ForegroundColor Red }
        }
    }
    return $failed
}

$coreLangFiles = @(Get-ChildItem (Join-Path $repoRoot "upstream\src\Localization\lang\*.json") | Select-Object -ExpandProperty FullName) +
                 @(Get-ChildItem (Join-Path $repoRoot "src\XiControl.Core\Localization\lang\*.json") | Select-Object -ExpandProperty FullName)
$extLangFiles  = @(Get-ChildItem (Join-Path $repoRoot "src\XiControl.Core\Localization\ext\*.json") | Select-Object -ExpandProperty FullName)

$err = 0
$err += Test-LangFolder -Label "Core lang/*.json" -BasePath (Join-Path $upstreamDir "src\Localization\lang\en.json") -TargetPaths $coreLangFiles
$err += Test-LangFolder -Label "Fork ext/*.json"  -BasePath (Join-Path $repoRoot "src\XiControl.Core\Localization\ext\en.json") -TargetPaths $extLangFiles

if ($err -gt 0) {
    Write-Host "`nLocalization check failed with $err file(s) having errors." -ForegroundColor Red
    exit 1
}
Write-Host "`nAll $($coreLangFiles.Count) core + $($extLangFiles.Count) extension language files are in 100% parity!" -ForegroundColor Green
