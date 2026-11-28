#requires -Version 5.1
<#
.SYNOPSIS
Runs the original, corrected control, and native positive-radiant baseboards on two Golden design days.
.EXAMPLE
After scripts/setup.ps1 and scripts/reference.ps1 -Mode Verify, run scripts/verify-radiant-design-days.ps1.
#>
[CmdletBinding()]
param([string] $UpstreamPath, [string] $ManagedToolsRoot)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')
$repo = Get-RepositoryRoot -ScriptDirectory $PSScriptRoot
if (-not $ManagedToolsRoot) { $ManagedToolsRoot = Join-Path $repo '.tools' }
if (-not $UpstreamPath) { $UpstreamPath = Join-Path $repo 'temp\reference\upstream\main' }
$scripts = Join-Path $repo 'tools\python-reference'
$result = Join-Path $repo ('temp\radiant-design-days\' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($result) | Out-Null
$saved = @{}
foreach ($name in @('DRAGONS_EVIDENCE_SOURCE_ROOT', 'DRAGONS_RADIANT_DESIGN_DAY_INPUT_DIRECTORY', 'NUGET_PACKAGES', 'PYTHONHASHSEED')) {
    $saved[$name] = [Environment]::GetEnvironmentVariable($name)
}
try {
    $env:DRAGONS_EVIDENCE_SOURCE_ROOT = $repo
    $env:DRAGONS_RADIANT_DESIGN_DAY_INPUT_DIRECTORY = $result
    $env:NUGET_PACKAGES = Join-Path $ManagedToolsRoot 'nuget\packages'
    $env:PYTHONHASHSEED = '0'
    $test = Join-Path $repo 'tests\SimpleDragon\Dragons.SimpleDragon.Core.Tests\Dragons.SimpleDragon.Core.Tests.csproj'
    & (Join-Path $ManagedToolsRoot 'dotnet\dotnet.exe') test $test -c Release --filter FullyQualifiedName~MainHvacTerminalEmissionTests --results-directory $result --logger 'trx;LogFileName=native-export.trx'
    if ($LASTEXITCODE -ne 0) { throw 'Native radiator export and field comparison failed.' }
    & (Join-Path $ManagedToolsRoot 'python\3.12.7\python.exe') -S -P -B -X utf8 (Join-Path $scripts 'bootstrap_reference.py') `
        --dependency-root (Join-Path $ManagedToolsRoot 'python-reference\3.12.7\site-packages') `
        --upstream-source (Join-Path $UpstreamPath 'src') --generator (Join-Path $scripts 'verify_main_hvac_radiant_design_days.py') `
        -- --repository-root $repo --upstream-root $UpstreamPath --managed-tools $ManagedToolsRoot --output $result
    if ($LASTEXITCODE -ne 0) { throw "The design-day evidence does not match. See $result." }
    Write-Host "Radiant baseboard design-day inputs, reports and summary: $result"
}
finally {
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
}
