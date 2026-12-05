$ErrorActionPreference = 'Stop'
$primaryConfigPath = Join-Path $PSScriptRoot 'rimworld-autopilot.json'
$legacyConfigPath = Join-Path $PSScriptRoot 'laya-control.json'
$configPath = if (Test-Path -LiteralPath $primaryConfigPath) { $primaryConfigPath } else { $legacyConfigPath }
$config = if (Test-Path -LiteralPath $configPath) { Get-Content -Raw -LiteralPath $configPath | ConvertFrom-Json } else { $null }
$python = if ($config -and $config.python_exe) {
    $configuredPython = [string]$config.python_exe
    if ([System.IO.Path]::IsPathRooted($configuredPython)) { [System.IO.Path]::GetFullPath($configuredPython) }
    else { [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot $configuredPython)) }
} else { Join-Path $PSScriptRoot '.venv\Scripts\python.exe' }
$bridge = Join-Path $PSScriptRoot 'rimworld_laya.py'
$apiUrl = if ($config -and $config.api_url) { [string]$config.api_url } else { 'http://localhost:8765' }
$interval = if ($config -and $config.interval) { [int]$config.interval } else { 15 }
$env:RIMWORLD_AUTOPILOT_PREFERENCES = Join-Path (Join-Path $env:LOCALAPPDATA 'RimWorld Autopilot') 'autopilot-preferences.json'

if (-not (Test-Path -LiteralPath $python)) {
    throw "Laya virtual environment not found: $python"
}

$pathArguments = @('-B', (Join-Path $PSScriptRoot 'rimworld_installation.py'), '--launch-check', '--running', '--api-url', $apiUrl)
if ($config -and $config.rimworld_path) { $pathArguments += @('--validate', [string]$config.rimworld_path) }
& $python @pathArguments | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Preview was not started. Check the RimWorld installation reported above.' }
& $python $bridge --api-url $apiUrl watch --interval $interval
