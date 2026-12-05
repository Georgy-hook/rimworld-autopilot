<#
Build a private Git snapshot of the full release commit. Do not run the setup on the builder.
Prerequisites: isolated CPython 3.10-3.12 with requirements-build.txt, signed Inno Setup
6.7 or later, and an InnoUnp executable that can read that compiler's format.
The selected output directory must be empty; private logs and extracted payload stay under WorkRoot.
#>
[CmdletBinding()]
param(
    [string]$PythonExe = 'python',
    [string]$Commit,
    [string]$InnoCompiler,
    [Parameter(Mandatory=$true)][string]$InnoInspector,
    [string]$WorkRoot = (Join-Path ([IO.Path]::GetTempPath()) 'rimworld-release-build'),
    [string]$OutputRoot
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
if (-not $Commit) {
    $Commit = (& git --no-optional-locks -C $root rev-parse --verify HEAD).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'A frozen release commit is required.' }
}
if ($Commit -notmatch '^[0-9a-fA-F]{40}$') { throw 'Pass a full Git commit hash.' }
if (-not $InnoCompiler) {
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe')
    )
    $InnoCompiler = $candidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
}
if (-not $InnoCompiler) { throw 'Set -InnoCompiler to the signed Inno Setup 6.7+ ISCC.exe.' }
if (-not $OutputRoot) { $OutputRoot = Join-Path $root 'dist\release-assets' }
# -s -B (not -I): import the sibling release_inputs helper, not user site or compiled caches.
& $PythonExe -s -B (Join-Path $root 'tools\build_windows_release.py') `
    --repo $root --commit $Commit --work $WorkRoot --out $OutputRoot `
    --iscc $InnoCompiler --inspector $InnoInspector
if ($LASTEXITCODE -ne 0) { throw 'Windows release build or static installer verification failed.' }
