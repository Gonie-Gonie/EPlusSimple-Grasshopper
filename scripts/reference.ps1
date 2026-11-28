#requires -Version 5.1

[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'Low')]
param(
    [ValidateSet('Generate', 'Verify')]
    [string] $Mode = 'Generate',

    [string] $OutputDirectory,

    [string] $BaselineDirectory,

    [string] $UpstreamPath,

    [switch] $Historical,

    [string] $HistoricalEnergyPlusRoot,

    [switch] $RefreshDependencies,

    [switch] $UpdateBaseline
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

. (Join-Path $PSScriptRoot 'common.ps1')

$repositoryRoot = Get-RepositoryRoot -ScriptDirectory $PSScriptRoot
$settingsPath = Join-Path $repositoryRoot '.tools\state\local.settings.json'
$lockName = if ($Historical) { 'upstream.lock.json' } else { 'main.lock.json' }
$lockPath = Join-Path (Join-Path $repositoryRoot 'upstream') $lockName
$upstreamLock = Get-Content -LiteralPath $lockPath -Encoding UTF8 -Raw | ConvertFrom-Json
$referenceVersion = [string] $upstreamLock.modules.epsimple.version
$requirementsPath = Join-Path $repositoryRoot 'tools\python-reference\requirements.lock.txt'
$bootstrapPath = Join-Path $repositoryRoot 'tools\python-reference\bootstrap_reference.py'
$dependencyVerifierPath = Join-Path $repositoryRoot 'tools\python-reference\verify_dependencies.py'
$generatorPath = Join-Path $repositoryRoot 'tools\python-reference\generate_reference.py'
$profileGeneratorPath = Join-Path $repositoryRoot 'tools\python-reference\generate_usage_profile_schedule_oracle.py'
$iddGeneratorPath = Join-Path $repositoryRoot 'tools\python-reference\generate_idd_schema_oracle.py'
$tempRoot = Join-Path $repositoryRoot 'temp'
$referenceTempRoot = Join-Path $tempRoot 'reference'
$logsRoot = Join-Path $referenceTempRoot 'logs'
$dependencyParent = Join-Path $repositoryRoot '.tools\python-reference\3.12.7'
$dependencyRoot = Join-Path $dependencyParent 'site-packages'
$dependencyStamp = Join-Path $dependencyParent 'installed.json'
$pipCache = Join-Path $referenceTempRoot 'pip-cache'
$pipWheel = Join-Path $repositoryRoot '.tools\python-reference\bootstrap\pip-24.3.1-py3-none-any.whl'
$pipWheelUri = 'https://files.pythonhosted.org/packages/ef/7d/500c9ad20238fcfcb4cb9243eede163594d7020ce87bd9610c9e02771876/pip-24.3.1-py3-none-any.whl'
$pipWheelSha256 = '3790624780082365f47549d032f3770eeb2b1e8bd1f7b2e02dace1afa361b4ed'
$requiredPythonVersion = '3.12.7'
$requiredEnergyPlusVersion = '24.2.0'
$requiredEnergyPlusBuild = '94a887817b'
$requiredEnergyPlusIddSha256 = '3b56fd8afb02a557f1c2cfb963cbc6f53963738bc6aa169f996d7a5175b324a2'
$requiredEnergyPlusEpJsonSchemaSha256 = 'aefb16d63495d170468ecab3c935f1aeb68eb07c6551403dd11cbba61cb136fa'

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $outputName = if ($Historical) { 'python-output' } else { 'main-output' }
    $OutputDirectory = Join-Path $referenceTempRoot $outputName
}
if ([string]::IsNullOrWhiteSpace($BaselineDirectory)) {
    $BaselineDirectory = Join-Path $repositoryRoot "fixtures\reference\python-$referenceVersion"
}

$outputRoot = Assert-RepositoryChildPath `
    -RepositoryRoot $repositoryRoot `
    -Path $OutputDirectory `
    -AllowedTopLevelNames @('temp')

$mutexHash = $null
$mutexHasher = [System.Security.Cryptography.SHA256]::Create()
try {
    $mutexBytes = [System.Text.Encoding]::UTF8.GetBytes(
        $repositoryRoot.ToLowerInvariant())
    $mutexHash = ([System.BitConverter]::ToString(
        $mutexHasher.ComputeHash($mutexBytes)) -replace '-', '').ToLowerInvariant()
}
finally {
    $mutexHasher.Dispose()
}
$referenceMutex = [System.Threading.Mutex]::new(
    $false,
    "Local\Dragons.Reference.$mutexHash")
$referenceMutexAcquired = $false
try {
    $referenceMutexAcquired = $referenceMutex.WaitOne(0)
}
catch [System.Threading.AbandonedMutexException] {
    $referenceMutexAcquired = $true
}
if (-not $referenceMutexAcquired) {
    $referenceMutex.Dispose()
    throw 'Another reference-oracle command is already running for this repository.'
}

$baselineRoot = Assert-RepositoryChildPath `
    -RepositoryRoot $repositoryRoot `
    -Path $BaselineDirectory `
    -AllowedTopLevelNames @('fixtures')
$dependencyParent = Assert-RepositoryChildPath `
    -RepositoryRoot $repositoryRoot `
    -Path $dependencyParent `
    -AllowedTopLevelNames @('.tools')

if ($Mode -eq 'Verify' -and $UpdateBaseline) {
    throw '-UpdateBaseline cannot be combined with -Mode Verify.'
}

foreach ($requiredFile in @(
    $settingsPath,
    $lockPath,
    $requirementsPath,
    $bootstrapPath,
    $dependencyVerifierPath,
    $generatorPath,
    $profileGeneratorPath,
    $iddGeneratorPath
)) {
    if (-not (Test-Path -LiteralPath $requiredFile -PathType Leaf)) {
        throw "Required reference-oracle input is missing: '$requiredFile'. Run 'dev.cmd setup' if local.settings.json is absent."
    }
}

$settings = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
$pythonSettings = $settings.PSObject.Properties['pythonOracle']
if ($null -eq $pythonSettings -or [string] $pythonSettings.Value.status -ne 'ready') {
    throw "The exact Python oracle is not configured. Run 'dev.cmd setup' without -SkipPythonInstall."
}

$pythonExecutable = [string] $pythonSettings.Value.executable
if (-not (Test-Path -LiteralPath $pythonExecutable -PathType Leaf)) {
    throw "The setup-selected Python executable no longer exists: '$pythonExecutable'. Re-run 'dev.cmd setup'."
}

# Preserve the pinned hash seed while preventing inherited Python search paths
# and automatic site-package discovery from entering the oracle process tree.
$env:PYTHONHOME = $null
$env:PYTHONPATH = $null
$pythonIdentity = @(& $pythonExecutable -S -P -B -X utf8 -c "import sys; print('%d.%d.%d' % sys.version_info[:3])" 2>$null)
if ($LASTEXITCODE -ne 0 -or $pythonIdentity.Count -eq 0 -or [string] $pythonIdentity[-1] -ne $requiredPythonVersion) {
    $reported = if ($pythonIdentity.Count -gt 0) { [string] $pythonIdentity[-1] } else { '<none>' }
    throw "Python $requiredPythonVersion is required for the reference oracle; configured interpreter reported '$reported'."
}

if ($Historical) {
    if ([string]::IsNullOrWhiteSpace($HistoricalEnergyPlusRoot)) {
        $HistoricalEnergyPlusRoot = "$env:SystemDrive\EnergyPlusV24-2-0"
    }
    $energyPlusIddPath = Join-Path $HistoricalEnergyPlusRoot 'Energy+.idd'
    $energyPlusEpJsonSchemaPath = Join-Path $HistoricalEnergyPlusRoot 'Energy+.schema.epJSON'
    foreach ($file in @($energyPlusIddPath, $energyPlusEpJsonSchemaPath)) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
            throw "Historical EnergyPlus 24.2 reference input missing at '$file'. Set -HistoricalEnergyPlusRoot to the 24.2 installation."
        }
    }
    $actualEnergyPlusIddSha256 = Get-Sha256 -Path $energyPlusIddPath
    if ($actualEnergyPlusIddSha256 -ne $requiredEnergyPlusIddSha256) {
        throw "EnergyPlus IDD hash mismatch. Expected '$requiredEnergyPlusIddSha256', found '$actualEnergyPlusIddSha256'."
    }
    $actualEnergyPlusEpJsonSchemaSha256 = Get-Sha256 -Path $energyPlusEpJsonSchemaPath
    if ($actualEnergyPlusEpJsonSchemaSha256 -ne $requiredEnergyPlusEpJsonSchemaSha256) {
        throw "Official EnergyPlus epJSON schema hash mismatch. Expected '$requiredEnergyPlusEpJsonSchemaSha256', found '$actualEnergyPlusEpJsonSchemaSha256'."
    }

}

if (-not $Historical) {
    $runtimeManifest = Get-Content (Join-Path $repositoryRoot 'resources\runtime\manifest.template.json') -Encoding UTF8 -Raw | ConvertFrom-Json
    if ($settings.energyPlus.status -ne 'ready' -or $settings.energyPlus.version -ne $runtimeManifest.energyplus_version) {
        throw "Set up EnergyPlus $($runtimeManifest.energyplus_version) using 'dev.cmd setup -InstallEnergyPlus -RequireEnergyPlus'."
    }
    $requiredEnergyPlusVersion = $runtimeManifest.energyplus_version
    $requiredEnergyPlusBuild = $runtimeManifest.energyplus_build
    $requiredEnergyPlusIddSha256 = $runtimeManifest.energyplus_idd_sha256
    $requiredEnergyPlusEpJsonSchemaSha256 = $runtimeManifest.energyplus_epjson_schema_sha256
    $energyPlusIddPath = $settings.energyPlus.idd
    $energyPlusEpJsonSchemaPath = $settings.energyPlus.epJsonSchema
}

$upstreamRepository = [string] $upstreamLock.repository
$upstreamCommit = [string] $upstreamLock.commit
$manageUpstream = [string]::IsNullOrWhiteSpace($UpstreamPath)
if ($manageUpstream) {
    $checkoutName = if ($Historical) { 'eplussimple' } else { 'main' }
    $UpstreamPath = Join-Path (Join-Path $referenceTempRoot 'upstream') $checkoutName
    $UpstreamPath = Assert-RepositoryChildPath `
        -RepositoryRoot $repositoryRoot `
        -Path $UpstreamPath `
        -AllowedTopLevelNames @('temp')
}
else {
    $UpstreamPath = [System.IO.Path]::GetFullPath($UpstreamPath)
}

function Invoke-CapturedNativeCommand {
    param(
        [Parameter(Mandatory = $true)]
        [string] $FilePath,

        [string[]] $ArgumentList = @(),

        [Parameter(Mandatory = $true)]
        [string] $FailureMessage
    )

    $previousErrorActionPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $output = @(& $FilePath @ArgumentList 2>&1)
        $exitCode = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousErrorActionPreference
    }

    if ($exitCode -ne 0) {
        throw "$FailureMessage (exit code $exitCode): $($output -join [Environment]::NewLine)"
    }

    return @($output)
}

function Reset-ReferenceOwnedTree {
    param(
        [Parameter(Mandatory = $true)]
        [string] $Path,

        [Parameter(Mandatory = $true)]
        [string[]] $AllowedTopLevelNames
    )

    $safePath = Assert-RepositoryChildPath `
        -RepositoryRoot $repositoryRoot `
        -Path $Path `
        -AllowedTopLevelNames $AllowedTopLevelNames
    if (-not (Test-Path -LiteralPath $safePath)) {
        return
    }

    Assert-NoReparsePoints -Path $safePath -AnchorPath $repositoryRoot
    if ($WhatIfPreference) {
        Write-Host "What if: remove reference-owned directory '$safePath'."
        return
    }

    Remove-Item -LiteralPath $safePath -Recurse -Force
}

function Get-CanonicalRemoteUrl {
    param([Parameter(Mandatory = $true)][string] $Url)

    return $Url.Trim().TrimEnd('/').ToLowerInvariant() -replace '\.git$', ''
}

function Test-UpstreamCheckoutAuthority {
    param(
        [Parameter(Mandatory = $true)][string] $Path,
        [Parameter(Mandatory = $true)][string] $Commit,
        [Parameter(Mandatory = $true)][string] $Repository
    )

    if (-not (Test-Path -LiteralPath (Join-Path $Path '.git') -PathType Container)) {
        return $false
    }
    $trackerRoot = Join-Path $repositoryRoot 'tools\upstream-tracker'
    $program = @'
from pathlib import Path
import sys
sys.path.insert(0, sys.argv[1])
from dragons_upstream_tracker.classifier import inspect_source_identity
identity = inspect_source_identity(
    Path(sys.argv[2]),
    expected_commit=sys.argv[3],
    expected_repository=sys.argv[4],
)
raise SystemExit(0 if identity.pin_verified else 1)
'@
    $previousBytecodePolicy = [Environment]::GetEnvironmentVariable(
        'PYTHONDONTWRITEBYTECODE',
        [EnvironmentVariableTarget]::Process)
    $previousErrorActionPreference = $ErrorActionPreference
    try {
        $env:PYTHONDONTWRITEBYTECODE = '1'
        $ErrorActionPreference = 'Continue'
        $null = @(& $pythonExecutable -S -P -B -X utf8 -c $program `
            $trackerRoot $Path $Commit $Repository 2>&1)
        return $LASTEXITCODE -eq 0
    }
    finally {
        [Environment]::SetEnvironmentVariable(
            'PYTHONDONTWRITEBYTECODE',
            $previousBytecodePolicy,
            [EnvironmentVariableTarget]::Process)
        $ErrorActionPreference = $previousErrorActionPreference
    }
}

function Initialize-UpstreamCheckout {
    $gitCommand = Get-Command git.exe -ErrorAction SilentlyContinue
    if ($null -eq $gitCommand) {
        $gitCommand = Get-Command git -ErrorAction SilentlyContinue
    }
    if ($null -eq $gitCommand) {
        throw 'Git is required to materialize the pinned Python reference source.'
    }

    if (Test-Path -LiteralPath $UpstreamPath) {
        $authoritative = Test-UpstreamCheckoutAuthority `
            -Path $UpstreamPath `
            -Commit $upstreamCommit `
            -Repository $upstreamRepository
        if (-not $authoritative) {
            if (-not $manageUpstream) {
                throw "The explicitly selected upstream checkout is not byte-exact at the pinned commit: '$UpstreamPath'."
            }
            Write-Host "Recreating non-authoritative managed reference checkout: $UpstreamPath"
            Reset-ReferenceOwnedTree -Path $UpstreamPath -AllowedTopLevelNames @('temp')
        }
    }

    $newCheckout = $false
    if (-not (Test-Path -LiteralPath $UpstreamPath -PathType Container)) {
        if (-not $manageUpstream) {
            throw "The explicitly selected upstream checkout does not exist: '$UpstreamPath'."
        }

        Ensure-Directory -Path (Split-Path -Parent $UpstreamPath)
        if ($PSCmdlet.ShouldProcess($UpstreamPath, "Clone pinned upstream repository $upstreamRepository")) {
            Invoke-LoggedNativeCommand `
                -FilePath $gitCommand.Source `
                -ArgumentList @('clone', '--filter=blob:none', '--no-checkout', $upstreamRepository, $UpstreamPath) `
                -LogPath (Join-Path $logsRoot 'upstream-clone.log') `
                -FailureMessage 'Cloning the Python reference source failed'
            Invoke-LoggedNativeCommand `
                -FilePath $gitCommand.Source `
                -ArgumentList @('-C', $UpstreamPath, 'config', '--local', 'core.autocrlf', 'false') `
                -LogPath (Join-Path $logsRoot 'upstream-git-config.log') `
                -FailureMessage 'Configuring the reference checkout for byte-exact verification failed'
            $newCheckout = $true
        }
    }

    if ($WhatIfPreference -and -not (Test-Path -LiteralPath (Join-Path $UpstreamPath '.git'))) {
        Write-Host "What if: fetch and check out upstream commit $upstreamCommit."
        return
    }

    if (-not (Test-Path -LiteralPath (Join-Path $UpstreamPath '.git') -PathType Container)) {
        throw "The upstream path is not a Git checkout: '$UpstreamPath'."
    }

    $remote = [string] (@(Invoke-CapturedNativeCommand `
        -FilePath $gitCommand.Source `
        -ArgumentList @('-C', $UpstreamPath, 'remote', 'get-url', 'origin') `
        -FailureMessage 'Reading the upstream origin failed')[-1])
    if ((Get-CanonicalRemoteUrl -Url $remote) -ne (Get-CanonicalRemoteUrl -Url $upstreamRepository)) {
        throw "The selected checkout origin '$remote' does not match the pinned repository '$upstreamRepository'."
    }

    if ($newCheckout) {
        if ($PSCmdlet.ShouldProcess($UpstreamPath, "Fetch and check out pinned upstream commit $upstreamCommit")) {
            Invoke-LoggedNativeCommand `
                -FilePath $gitCommand.Source `
                -ArgumentList @('-C', $UpstreamPath, 'fetch', '--depth', '1', 'origin', $upstreamCommit) `
                -LogPath (Join-Path $logsRoot 'upstream-fetch.log') `
                -FailureMessage 'Fetching the pinned Python reference commit failed'
            Invoke-LoggedNativeCommand `
                -FilePath $gitCommand.Source `
                -ArgumentList @('-C', $UpstreamPath, 'checkout', '--detach', $upstreamCommit) `
                -LogPath (Join-Path $logsRoot 'upstream-checkout.log') `
                -FailureMessage 'Checking out the pinned Python reference commit failed'
        }
    }
    else {
        $dirty = @(Invoke-CapturedNativeCommand `
            -FilePath $gitCommand.Source `
            -ArgumentList @('-C', $UpstreamPath, 'status', '--porcelain', '--untracked-files=normal') `
            -FailureMessage 'Checking the upstream worktree failed')
        if ($dirty.Count -gt 0 -and -not [string]::IsNullOrWhiteSpace(($dirty -join ''))) {
            throw "The selected upstream checkout has local changes. The oracle will not overwrite them: '$UpstreamPath'."
        }
    }

    $currentCommit = [string] (@(Invoke-CapturedNativeCommand `
        -FilePath $gitCommand.Source `
        -ArgumentList @('-C', $UpstreamPath, 'rev-parse', 'HEAD') `
        -FailureMessage 'Reading the upstream commit failed')[-1])
    if (-not $newCheckout -and -not $currentCommit.Equals($upstreamCommit, [System.StringComparison]::OrdinalIgnoreCase)) {
        if (-not $manageUpstream) {
            throw "Explicit upstream checkout is at $currentCommit; expected $upstreamCommit."
        }

        if ($PSCmdlet.ShouldProcess($UpstreamPath, "Fetch and check out pinned upstream commit $upstreamCommit")) {
            Invoke-LoggedNativeCommand `
                -FilePath $gitCommand.Source `
                -ArgumentList @('-C', $UpstreamPath, 'fetch', '--depth', '1', 'origin', $upstreamCommit) `
                -LogPath (Join-Path $logsRoot 'upstream-fetch.log') `
                -FailureMessage 'Fetching the pinned Python reference commit failed'
            Invoke-LoggedNativeCommand `
                -FilePath $gitCommand.Source `
                -ArgumentList @('-C', $UpstreamPath, 'checkout', '--detach', $upstreamCommit) `
                -LogPath (Join-Path $logsRoot 'upstream-checkout.log') `
                -FailureMessage 'Checking out the pinned Python reference commit failed'
        }
    }

    if (-not $WhatIfPreference) {
        $verifiedCommit = [string] (@(Invoke-CapturedNativeCommand `
            -FilePath $gitCommand.Source `
            -ArgumentList @('-C', $UpstreamPath, 'rev-parse', 'HEAD') `
            -FailureMessage 'Verifying the upstream commit failed')[-1])
        if (-not $verifiedCommit.Equals($upstreamCommit, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "Pinned upstream checkout verification failed: expected $upstreamCommit, found $verifiedCommit."
        }
        if (-not (Test-UpstreamCheckoutAuthority `
            -Path $UpstreamPath `
            -Commit $upstreamCommit `
            -Repository $upstreamRepository)) {
            throw "Pinned upstream checkout is not byte-exact and free of extra files: '$UpstreamPath'."
        }
    }
}

function Assert-ReferenceDependencies {
    $verificationArguments = @(
        '-I', '-S', '-B',
        '-X', 'utf8',
        $dependencyVerifierPath,
        '--dependency-root', $dependencyRoot,
        '--requirements', $requirementsPath,
        '--pip-wheel', $pipWheel
    )
    Invoke-LoggedNativeCommand `
        -FilePath $pythonExecutable `
        -ArgumentList $verificationArguments `
        -LogPath (Join-Path $logsRoot 'python-dependencies-verify.log') `
        -FailureMessage 'Verifying the exact repo-local Python dependency closure failed'
}

function Install-ReferenceDependencies {
    $requirementsSha256 = Get-Sha256 -Path $requirementsPath
    $dependencyReady = $false
    $pipWheelReady = `
        (Test-Path -LiteralPath $pipWheel -PathType Leaf) -and `
        ((Get-Sha256 -Path $pipWheel) -eq $pipWheelSha256)
    if (-not $RefreshDependencies -and
        (Test-Path -LiteralPath $dependencyRoot -PathType Container) -and
        (Test-Path -LiteralPath $dependencyStamp -PathType Leaf) -and
        $pipWheelReady) {
        try {
            $stamp = Get-Content -LiteralPath $dependencyStamp -Raw | ConvertFrom-Json
            $dependencyReady = `
                ([string] $stamp.pythonVersion -eq $requiredPythonVersion) -and `
                ([string] $stamp.requirementsSha256 -eq $requirementsSha256) -and `
                ([string] $stamp.pipWheelSha256 -eq $pipWheelSha256)
        }
        catch {
            $dependencyReady = $false
        }
    }

    if ($dependencyReady) {
        Assert-ReferenceDependencies
        Write-Host "Python reference dependencies: ready ($dependencyRoot)"
        return
    }

    $stagingRoot = Join-Path $dependencyParent 'site-packages.staging'
    Reset-ReferenceOwnedTree -Path $stagingRoot -AllowedTopLevelNames @('.tools')
    Ensure-Directory -Path $stagingRoot
    Ensure-Directory -Path (Split-Path -Parent $pipWheel)
    Ensure-Directory -Path $pipCache

    $downloadPip = -not (Test-Path -LiteralPath $pipWheel -PathType Leaf)
    if (-not $downloadPip) {
        $downloadPip = (Get-Sha256 -Path $pipWheel) -ne $pipWheelSha256
    }
    if ($downloadPip) {
        if ($PSCmdlet.ShouldProcess($pipWheel, 'Download the pinned bootstrap pip wheel')) {
            [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
            Invoke-WebRequest -UseBasicParsing -Uri $pipWheelUri -OutFile $pipWheel
        }
    }

    if ($WhatIfPreference) {
        Write-Host "What if: verify pip wheel and install pinned requirements into '$dependencyRoot'."
        return
    }

    $actualPipHash = Get-Sha256 -Path $pipWheel
    if ($actualPipHash -ne $pipWheelSha256) {
        throw "Bootstrap pip wheel SHA-256 mismatch. Expected $pipWheelSha256; got $actualPipHash."
    }

    $pipCode = @'
import sys
sys.path.insert(0, sys.argv[1])
from pip._internal.cli.main import main
raise SystemExit(main(sys.argv[2:]))
'@
    $pipArguments = @(
        '-I', '-S', '-B',
        '-X', 'utf8',
        '-c', $pipCode,
        $pipWheel,
        'install',
        '--disable-pip-version-check',
        '--no-input',
        '--no-deps',
        '--requirement', $requirementsPath,
        '--target', $stagingRoot,
        '--cache-dir', $pipCache
    )
    Invoke-LoggedNativeCommand `
        -FilePath $pythonExecutable `
        -ArgumentList $pipArguments `
        -LogPath (Join-Path $logsRoot 'python-dependencies.log') `
        -FailureMessage 'Installing Python reference dependencies failed'

    Reset-ReferenceOwnedTree -Path $dependencyRoot -AllowedTopLevelNames @('.tools')
    Move-Item -LiteralPath $stagingRoot -Destination $dependencyRoot
    Assert-ReferenceDependencies
    $stamp = [ordered] @{
        schema = 'dragons.python-reference.dependencies.v1'
        pythonVersion = $requiredPythonVersion
        requirementsSha256 = $requirementsSha256
        pipVersion = '24.3.1'
        pipWheelSha256 = $pipWheelSha256
    }
    Write-Utf8JsonIfChanged -InputObject $stamp -Path $dependencyStamp -Depth 4
}

function Reset-OutputDirectory {
    if (-not (Test-Path -LiteralPath $outputRoot -PathType Container)) {
        Ensure-Directory -Path $outputRoot
        return
    }

    Assert-NoReparsePoints -Path $outputRoot -AnchorPath $repositoryRoot
    foreach ($item in @(Get-ChildItem -LiteralPath $outputRoot -Force)) {
        $safeItem = Assert-RepositoryChildPath `
            -RepositoryRoot $repositoryRoot `
            -Path $item.FullName `
            -AllowedTopLevelNames @('temp')
        if ($WhatIfPreference) {
            Write-Host "What if: remove prior reference output '$safeItem'."
        }
        else {
            Remove-Item -LiteralPath $safeItem -Recurse -Force
        }
    }
}

function Get-TreeHashes {
    param([Parameter(Mandatory = $true)][string] $Root)

    $result = [ordered] @{}
    if (-not (Test-Path -LiteralPath $Root -PathType Container)) {
        return $result
    }
    foreach ($file in @(Get-ChildItem -LiteralPath $Root -File -Recurse | Sort-Object FullName)) {
        $relative = $file.FullName.Substring(([System.IO.Path]::GetFullPath($Root).TrimEnd('\', '/')).Length).TrimStart('\', '/') -replace '\\', '/'
        $result[$relative] = Get-Sha256 -Path $file.FullName
    }
    return $result
}

function Assert-ReferenceMatchesBaseline {
    if (-not (Test-Path -LiteralPath $baselineRoot -PathType Container)) {
        throw "Reference baseline is missing: '$baselineRoot'. Generate and review it, then run 'dev.cmd reference -UpdateBaseline'."
    }

    $actual = Get-TreeHashes -Root $outputRoot
    $expected = Get-TreeHashes -Root $baselineRoot
    $actualKeys = @($actual.Keys)
    $expectedKeys = @($expected.Keys)
    $differences = New-Object System.Collections.Generic.List[string]

    foreach ($path in $expectedKeys) {
        if (-not $actual.Contains($path)) {
            $differences.Add("missing output: $path")
        }
        elseif ([string] $actual[$path] -ne [string] $expected[$path]) {
            $differences.Add("content differs: $path")
        }
    }
    foreach ($path in $actualKeys) {
        if (-not $expected.Contains($path)) {
            $differences.Add("unexpected output: $path")
        }
    }

    if ($differences.Count -gt 0) {
        throw "Python reference output differs from the reviewed baseline:`n - $($differences -join "`n - ")"
    }

    Write-Host "Reference baseline verified: $($actualKeys.Count) files match."
}

function Update-ReferenceBaseline {
    Ensure-Directory -Path $baselineRoot
    Assert-NoReparsePoints -Path $baselineRoot -AnchorPath $repositoryRoot
    foreach ($item in @(Get-ChildItem -LiteralPath $baselineRoot -Force)) {
        $safeItem = Assert-RepositoryChildPath `
            -RepositoryRoot $repositoryRoot `
            -Path $item.FullName `
            -AllowedTopLevelNames @('fixtures')
        if ($WhatIfPreference) {
            Write-Host "What if: remove superseded baseline '$safeItem'."
        }
        else {
            Remove-Item -LiteralPath $safeItem -Recurse -Force
        }
    }

    foreach ($file in @(Get-ChildItem -LiteralPath $outputRoot -File -Recurse)) {
        $relative = $file.FullName.Substring($outputRoot.Length).TrimStart('\', '/')
        $destination = Join-Path $baselineRoot $relative
        if ($PSCmdlet.ShouldProcess($destination, 'Copy reviewed Python reference output into the tracked baseline')) {
            Ensure-Directory -Path (Split-Path -Parent $destination)
            Copy-Item -LiteralPath $file.FullName -Destination $destination -Force
        }
    }
    Write-Host "Reference baseline updated: $baselineRoot"
}

Ensure-Directory -Path $referenceTempRoot
Ensure-Directory -Path $logsRoot
if ($WhatIfPreference) {
    Write-Host "What if: generate EPlusSimple $referenceVersion reference outputs into '$outputRoot'."
    return
}

if ($Historical) {
    # Several historical generators also digest the native implementation and tests.
    $archiveHelper = Join-Path $repositoryRoot 'tools\python-reference\historical_port.py'
    $archive = [string] (@(Invoke-CapturedNativeCommand -FilePath $pythonExecutable -ArgumentList @(
        '-I', '-S', '-B', '-X', 'utf8', $archiveHelper, $repositoryRoot
    ) -FailureMessage 'Preparing the historical port failed')[-1])
    $archive = Assert-RepositoryChildPath -RepositoryRoot $repositoryRoot -Path $archive -AllowedTopLevelNames @('temp')
    $historicalSettingsPath = Join-Path $archive '.tools\state\local.settings.json'
    Ensure-Directory -Path (Split-Path -Parent $historicalSettingsPath)
    $settings.energyPlus = [pscustomobject] @{
        status = 'ready'
        version = $requiredEnergyPlusVersion
        build = $requiredEnergyPlusBuild
        root = $HistoricalEnergyPlusRoot
        idd = $energyPlusIddPath
        epJsonSchema = $energyPlusEpJsonSchemaPath
    }
    Write-Utf8JsonIfChanged -InputObject $settings -Path $historicalSettingsPath -Depth 12
    $archiveArguments = @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $archive 'scripts\reference.ps1')
    )
    if (-not $manageUpstream) { $archiveArguments += @('-UpstreamPath', $UpstreamPath) }
    if ($RefreshDependencies) { $archiveArguments += '-RefreshDependencies' }
    Invoke-LoggedNativeCommand -FilePath (Join-Path $PSHOME 'powershell.exe') -ArgumentList $archiveArguments -LogPath (Join-Path $logsRoot 'historical-reference.log') -FailureMessage 'Regenerating the historical oracle failed'
    Reset-OutputDirectory
    foreach ($item in (Get-ChildItem (Join-Path $archive 'temp\reference\python-output') -File)) {
        Copy-Item -LiteralPath $item.FullName -Destination $outputRoot
    }
}
else {
    Initialize-UpstreamCheckout
    Install-ReferenceDependencies
    Reset-OutputDirectory

    $env:PYTHONHASHSEED = '0'
    $env:PYTHONUTF8 = '1'
    $env:PYTHONDONTWRITEBYTECODE = '1'
    $upstreamSource = Join-Path $UpstreamPath 'src'
    $profileOraclePath = Join-Path $outputRoot 'usage-profile-schedule-oracle.json'
    $profileGeneratorArguments = @(
        '-S', '-P', '-B',
        '-X', 'utf8',
        $bootstrapPath,
        '--dependency-root', $dependencyRoot,
        '--upstream-source', $upstreamSource,
        '--generator', $profileGeneratorPath,
        '--',
        '--output', $profileOraclePath,
        '--custom-grm', (Join-Path $UpstreamPath $upstreamLock.fixtures.kitchen_sink_grm),
        '--upstream-commit', $upstreamCommit
    )
    Invoke-LoggedNativeCommand `
        -FilePath $pythonExecutable `
        -ArgumentList $profileGeneratorArguments `
        -LogPath (Join-Path $logsRoot 'python-usage-profile-reference.log') `
        -FailureMessage 'Generating the Python usage-profile reference oracle failed'

    $moduleOracles = [ordered]@{
        'generate_schedule_predicates_oracle.py' = 'schedule-predicates-oracle.json.gz'
        'generate_current_shape_oracle.py' = 'shape-cases.json.gz'
        'generate_profile_core_arithmetic.py' = 'profile-core-and-arithmetic.json.gz'
        'generate_construction_cases.py' = 'construction-cases.json.gz'
        'generate_schedule_type_cases.py' = 'schedule-type-cases.json'
        'generate_main_hvac_enums.py' = 'hvac-enums-oracle.json'
        'generate_main_hvac_resources.py' = 'hvac-resources-oracle.json'
        'generate_main_hvac_appenders.py' = 'hvac-appender-runtime.json'
        'generate_main_hvac_sources.py' = 'hvac-sources-oracle.json'
        'generate_opaque_construction_cases.py' = 'opaque-construction-cases.json'
        'generate_model_summary_cases.py' = 'model-summaries.json'
        'generate_construction_idf_cases.py' = 'construction-idf-cases.json.gz'
        'generate_model_execution_routes.py' = 'model-execution-routes.json'
        'generate_building_geometry_routes.py' = 'building-geometry-routes.json.gz'
        'generate_current_constant_families.py' = 'current-constant-families.json'
        'generate_current_utils.py' = 'current-utils.json'
        'generate_current_terminal_models.py' = 'current-terminal-models.json.gz'
        'generate_current_shape_idf.py' = 'current-shape-idf.json.gz'
        'generate_current_polygon_boundaries.py' = 'current-polygon-boundaries.json'
        'generate_current_construction_markers.py' = 'current-construction-markers.json'
        'generate_current_physical_constructions.py' = 'current-physical-constructions.json.gz'
        'generate_main_hvac_plant_equipment.py' = 'hvac-plant-equipment.json'
        'generate_main_hvac_terminals.py' = 'hvac-terminals.json'
        'generate_main_hvac_terminal_emission.py' = 'hvac-terminal-emission.json'
        'generate_main_hvac_generation.py' = 'hvac-generation.json'
        'generate_main_hvac_plant_names.py' = 'hvac-plant-names.json'
        'generate_current_grr.py' = 'current-grr.json.gz'
        'generate_current_usage_profile.py' = 'current-usage-profile.json.gz'
    }
    foreach ($generatorName in $moduleOracles.Keys) {
        $moduleArguments = @(
            '-S', '-P', '-B', '-X', 'utf8', $bootstrapPath,
            '--dependency-root', $dependencyRoot, '--upstream-source', $upstreamSource,
            '--generator', (Join-Path $repositoryRoot "tools\python-reference\$generatorName"),
            '--', '--repository-root', $repositoryRoot, '--upstream-root', $UpstreamPath,
            '--output', (Join-Path $outputRoot $moduleOracles[$generatorName])
        )
        Invoke-LoggedNativeCommand -FilePath $pythonExecutable -ArgumentList $moduleArguments `
            -LogPath (Join-Path $logsRoot "$generatorName.log") `
            -FailureMessage "Generating the $generatorName reference failed"
    }

    $iddOraclePath = Join-Path $outputRoot "idd-$requiredEnergyPlusVersion.schema.json.gz"
    $iddGeneratorArguments = @(
        '-S', '-P', '-B',
        '-X', 'utf8',
        $bootstrapPath,
        '--dependency-root', $dependencyRoot,
        '--upstream-source', $upstreamSource,
        '--generator', $iddGeneratorPath,
        '--',
        '--idd', $energyPlusIddPath,
        '--epjson-schema', $energyPlusEpJsonSchemaPath,
        '--output', $iddOraclePath,
        '--upstream-commit', $upstreamCommit,
        '--expected-sha256', $requiredEnergyPlusIddSha256,
        '--expected-epjson-sha256', $requiredEnergyPlusEpJsonSchemaSha256,
        '--expected-version', $requiredEnergyPlusVersion,
        '--expected-build', $requiredEnergyPlusBuild
    )
    Invoke-LoggedNativeCommand `
        -FilePath $pythonExecutable `
        -ArgumentList $iddGeneratorArguments `
        -LogPath (Join-Path $logsRoot 'python-idd-reference.log') `
        -FailureMessage 'Generating the EnergyPlus IDD reference oracle failed'

    $generatorArguments = @(
        '-S', '-P', '-B',
        '-X', 'utf8',
        $bootstrapPath,
        '--dependency-root', $dependencyRoot,
        '--upstream-source', $upstreamSource,
        '--generator', $generatorPath,
        '--',
        '--repository-root', $repositoryRoot,
        '--upstream-root', $UpstreamPath,
        '--lock', $lockPath,
        '--idd', $energyPlusIddPath,
        '--output', $outputRoot
    )
    Invoke-LoggedNativeCommand `
        -FilePath $pythonExecutable `
        -ArgumentList $generatorArguments `
        -LogPath (Join-Path $logsRoot 'python-reference.log') `
        -FailureMessage 'Generating the Python reference oracle failed'

}

if ($UpdateBaseline) {
    Update-ReferenceBaseline
}
if ($Mode -eq 'Verify') {
    Assert-ReferenceMatchesBaseline
}

Write-Host "Python reference output: $outputRoot"
$referenceMutex.ReleaseMutex()
$referenceMutex.Dispose()
