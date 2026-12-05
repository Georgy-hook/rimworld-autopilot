[CmdletBinding()]
param(
    [string]$RimWorldPath = '',
    [ValidateSet('cuda', 'cpu', 'auto')]
    [string]$Device = 'auto',
    [switch]$InstallMods
)

$ErrorActionPreference = 'Stop'
$projectDir = $PSScriptRoot
$version = (Get-Content -LiteralPath (Join-Path $projectDir 'VERSION') -Raw).Trim()
$venvPython = Join-Path $projectDir '.venv\Scripts\python.exe'
$configPath = Join-Path $projectDir 'rimworld-autopilot.json'
if (-not (Test-Path -LiteralPath $configPath)) { $configPath = Join-Path $projectDir 'laya-control.json' }
$config = if (Test-Path -LiteralPath $configPath) { Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json } else { [pscustomobject]@{} }
if (-not $RimWorldPath -and $config.rimworld_path) { $RimWorldPath = [string]$config.rimworld_path }
if (-not $PSBoundParameters.ContainsKey('Device') -and $config.device -in @('cuda', 'cpu', 'auto')) { $Device = [string]$config.device }

$env:PYTHONIOENCODING = 'utf-8'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()
$pathHelper = Join-Path $projectDir 'rimworld_installation.py'
$bootstrap = $venvPython
$prefix = @()
if (-not (Test-Path -LiteralPath $venvPython)) {
    $launcher = Get-Command py -ErrorAction SilentlyContinue
    $bootstrap = $null
    if ($launcher) {
        foreach ($selector in @('-3.12', '-3.11', '-3.10')) {
            try {
                & $launcher.Source $selector -c 'pass' 2>$null
            } catch {
                continue
            }
            if ($LASTEXITCODE -eq 0) {
                $bootstrap = $launcher.Source
                $prefix = @($selector)
                break
            }
        }
    }
    if (-not $bootstrap) {
        $python = Get-Command python -ErrorAction SilentlyContinue
        if (-not $python) { throw 'Python 3.10-3.12 was not found. Install Python and rerun this script.' }
        $bootstrap = $python.Source
    }
}
& $bootstrap @prefix -c 'import sys; sys.exit(0 if (3,10) <= sys.version_info[:2] <= (3,12) else 1)'
if ($LASTEXITCODE -ne 0) { throw 'This setup requires Python 3.10-3.12.' }

# Preview only. No prompt, network, venv, mod, or profile change without consent.
$pathArguments = @('-B', $pathHelper, '--setup-plan', '--application-dir', $projectDir)
if ($RimWorldPath) { $pathArguments += @('--validate', $RimWorldPath) }
$result = & $bootstrap @prefix @pathArguments
if ($LASTEXITCODE -ne 0) { throw 'Could not preview the selected installation. See the reason above.' }
$target = ($result | ConvertFrom-Json)
if ($target.mode -notin @('1.6','1.7') -or -not $target.path) { throw 'No verified setup target.' }
$RimWorldPath = [string]$target.path
if ($target.mode -eq '1.7') {
    if (-not $target.ready) {
        Write-Host "RimWorld must be closed. RIMAPI 1.12.0.1 and Harmony 3.0.4.0 for: $RimWorldPath"
        Write-Host "Proposed changes: $($target.changes -join ', ')"
        Write-Host "Existing files are backed up under: $(Join-Path $projectDir 'mod-backups')"
        if (-not $InstallMods) {
            throw "Close RimWorld, then rerun: .\Install.ps1 -RimWorldPath '$($RimWorldPath.Replace("'", "''"))' -Device $Device -InstallMods"
        }
        # Progress/backup are human output, not JSON. Apply only this preview's token.
        & $bootstrap @prefix -B $pathHelper --apply-setup-mods --validate $RimWorldPath --application-dir $projectDir --plan-token $target.token
        if ($LASTEXITCODE -ne 0) { throw 'The confirmed mod setup did not complete. See the reason above.' }
    } else {
        Write-Host 'Verified 1.7 mods and profile already match. Skipping mod acquisition and installation.'
    }
    & $bootstrap @prefix -B $pathHelper --setup-check --validate $RimWorldPath --expected-mode '1.7' --application-dir $projectDir | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'The installed game/profile did not pass its final readiness check.' }
}
if (-not (Test-Path -LiteralPath $venvPython)) {
    & $bootstrap @prefix -m venv (Join-Path $projectDir '.venv')
    if ($LASTEXITCODE -ne 0) { throw 'Creating the Python environment failed.' }
}
$env:USE_TF = '0'
& $venvPython -m pip install --upgrade pip
if ($LASTEXITCODE -ne 0) { throw 'Updating pip failed.' }
if ($Device -eq 'cpu') {
    & $venvPython -m pip install torch --index-url https://download.pytorch.org/whl/cpu
    if ($LASTEXITCODE -ne 0) { throw 'Installing CPU PyTorch failed.' }
}
& $venvPython -m pip install -r (Join-Path $projectDir 'requirements.txt')
if ($LASTEXITCODE -ne 0) { throw 'Installing Python dependencies failed.' }
& $venvPython (Join-Path $projectDir 'laya_runtime.py') --device $Device --output (Join-Path $projectDir 'model-device.json')
if ($LASTEXITCODE -ne 0) { throw 'Checking the local model runtime failed.' }

if ($target.mode -eq '1.6') {
    & $venvPython -B $pathHelper --install-mod (Join-Path $projectDir 'vendor\RIMAPI') --game $RimWorldPath --backup-root (Join-Path $projectDir 'mod-backups')
    if ($LASTEXITCODE -ne 0) { throw 'Installing the 1.6 mod failed.' }
}
# Recheck the original selection/mode before persisting success.
& $venvPython -B $pathHelper --configure-source $projectDir --expected-mode $target.mode --validate $RimWorldPath --device $Device | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Game or profile changed, or the application configuration could not be saved.' }
Write-Host "Configured RimWorld Autopilot $version for $($target.mode)."
if ($target.mode -eq '1.6') { Write-Host 'Enable Harmony and the 1.6 RIMAPI mod, then restart RimWorld.' }
else { Write-Host 'Verified the 1.7 packages and ordinary profile. Local RIMAPI: http://127.0.0.1:8765.' }
Write-Host 'Open the control center when ready. Setup did not start RimWorld or a worker.'
