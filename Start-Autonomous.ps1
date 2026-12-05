param(
    [switch]$StartNow
)

$ErrorActionPreference = 'Stop'
$primaryConfigPath = Join-Path $PSScriptRoot 'rimworld-autopilot.json'
$legacyConfigPath = Join-Path $PSScriptRoot 'laya-control.json'
$configPath = if (Test-Path -LiteralPath $primaryConfigPath) { $primaryConfigPath } else { $legacyConfigPath }
$config = if (Test-Path -LiteralPath $configPath) { Get-Content -Raw -LiteralPath $configPath | ConvertFrom-Json } else { $null }
$python = if ($config -and $config.python_exe) {
    $configuredPython = [string]$config.python_exe
    if ([System.IO.Path]::IsPathRooted($configuredPython)) {
        [System.IO.Path]::GetFullPath($configuredPython)
    } else {
        [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot $configuredPython))
    }
} else { Join-Path $PSScriptRoot '.venv\Scripts\python.exe' }
$director = Join-Path $PSScriptRoot 'colony_director.py'
$dataDir = Join-Path $env:LOCALAPPDATA 'RimWorld Autopilot'
$env:RIMWORLD_AUTOPILOT_PREFERENCES = Join-Path $dataDir 'autopilot-preferences.json'
$env:PYTHONIOENCODING = 'utf-8'
$logDir = Join-Path $dataDir 'logs'
$log = Join-Path $logDir 'decisions.jsonl'
$state = Join-Path $logDir 'colony-state.json'
$pidFile = Join-Path $logDir 'director.pid'
$runtimeStatus = Join-Path $logDir 'runtime-status.json'
$device = if ($config -and $config.device) { [string]$config.device } else { 'auto' }
$apiUrl = if ($config -and $config.api_url) { [string]$config.api_url } else { 'http://localhost:8765' }
$interval = if ($config -and $config.interval) { [int]$config.interval } else { 10 }

if (-not (Test-Path -LiteralPath $python)) {
    throw "Laya virtual environment not found: $python"
}

function Assert-SupportedRimWorld([switch]$Running) {
    $pathArguments = @('-B', (Join-Path $PSScriptRoot 'rimworld_installation.py'), '--launch-check', '--api-url', $apiUrl)
    if ($config -and $config.rimworld_path) { $pathArguments += @('--validate', [string]$config.rimworld_path) }
    if ($Running) { $pathArguments += '--running' }
    & $python @pathArguments | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Autopilot was not started. Check the RimWorld installation reported above.' }
}

if (-not $StartNow) {
    Assert-SupportedRimWorld
    Write-Host 'Load or create a RimWorld colony first.' -ForegroundColor Cyan
    Read-Host 'When the colony map is visible, press Enter to start Laya'
    Start-Sleep -Seconds 5
}
Assert-SupportedRimWorld -Running
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
& $python -u $director --device $device --interval $interval --api-url $apiUrl --log $log --state $state --pid-file $pidFile --runtime-status $runtimeStatus
