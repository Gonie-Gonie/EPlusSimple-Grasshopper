#requires -Version 5.1

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $PackagesRoot,

    [Parameter(Mandatory = $true)]
    [string] $StageRoot,

    [Parameter(Mandatory = $true)]
    [string] $SpecPath,

    [Parameter(Mandatory = $true)]
    [string] $DotNetExecutable,

    [string] $ReportPath,
    [switch] $NoRestore
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$repositoryRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
. (Join-Path $repositoryRoot 'scripts\common.ps1')
$distributionManifestPath = Join-Path $repositoryRoot 'resources\runtime\distributions.json'

$spec = Get-Content -LiteralPath $SpecPath -Raw | ConvertFrom-Json
$version = [string] $spec.version
if ([string]::IsNullOrWhiteSpace($version)) {
    throw 'Package specification version is empty.'
}

$propsText = [System.IO.File]::ReadAllText((Join-Path $repositoryRoot 'Directory.Build.props'))
foreach ($expected in @(
    "<VersionPrefix>$version</VersionPrefix>",
    "<AssemblyVersion>$version.0</AssemblyVersion>",
    "<FileVersion>$version.0</FileVersion>")) {
    if (-not $propsText.Contains($expected)) {
        throw "Central build metadata is missing '$expected'."
    }
}

foreach ($packageInfo in @(
    'src\InvisibleDragon\Dragons.InvisibleDragon.Core\PackageInfo.cs',
    'src\SimpleDragon\Dragons.SimpleDragon.Core\PackageInfo.cs')) {
    $text = [System.IO.File]::ReadAllText((Join-Path $repositoryRoot $packageInfo))
    if ($text -notmatch ('public const string Version\s*=\s*"' + [regex]::Escape($version) + '";')) {
        throw "PackageInfo version does not match $version in '$packageInfo'."
    }
}

$manifestRoot = Join-Path $repositoryRoot 'packaging\manifests'
$sourceManifests = @(Get-ChildItem -LiteralPath $manifestRoot -File -Filter '*.yml')
if ($sourceManifests.Count -ne @($spec.products).Count) {
    throw 'The packaging manifest directory must contain exactly one manifest per product.'
}

foreach ($product in @($spec.products)) {
    $productId = [string] $product.id
    $manifestPath = Join-Path $manifestRoot ($productId + '.yml')
    $manifest = [System.IO.File]::ReadAllText($manifestPath)
    if ($manifest -notmatch ('(?m)^name:\s*' + [regex]::Escape($productId) + '\s*$') -or
        $manifest -notmatch ('(?m)^version:\s*' + [regex]::Escape($version) + '\s*$') -or
        $manifest -notmatch '(?m)^icon:\s*icon\.png\s*$') {
        throw "Source Yak manifest identity/version/icon mismatch: '$manifestPath'."
    }

    $canonicalIcon = Join-Path $repositoryRoot (
        "resources\icons\generated\{0}\{0}-256.png" -f $productId)
    if (-not (Test-Path -LiteralPath $canonicalIcon -PathType Leaf)) {
        throw "Canonical package icon is missing: '$canonicalIcon'."
    }

    $legacyProductRoot = Join-Path $repositoryRoot (Join-Path 'packaging' $productId)
    if (Test-Path -LiteralPath $legacyProductRoot) {
        throw "Product manifests and duplicate icons must not use '$legacyProductRoot'."
    }
}

foreach ($generatedRoot in @($PackagesRoot, $StageRoot)) {
    foreach ($path in @(Get-ChildItem -LiteralPath $generatedRoot -Recurse -Force)) {
        $relative = $path.FullName.Substring(
            [System.IO.Path]::GetFullPath($generatedRoot).TrimEnd('\', '/').Length)
        if ($relative -match '(?i)(?:^|[\\/])(idragon|epsimple|snu-bslab)(?:[\\/]|$)') {
            throw "Generated package path uses a non-product ownership/name segment: '$relative'."
        }
    }
}

Set-RepositoryBuildEnvironment -RepositoryRoot $repositoryRoot -DotNetExecutable $DotNetExecutable
$project = Join-Path $repositoryRoot 'tools\package-verify\Dragons.PackageVerifier.csproj'
$buildLog = Join-Path $repositoryRoot 'temp\packaging\logs\package-verifier-build.log'
$buildArguments = @('build', $project, '--configuration', 'Release', '--nologo')
if ($NoRestore) {
    $buildArguments += '--no-restore'
}
Invoke-LoggedNativeCommand `
    -FilePath $DotNetExecutable `
    -ArgumentList $buildArguments `
    -LogPath $buildLog `
    -FailureMessage 'Package verifier build failed'

$arguments = @(
    'run',
    '--project', $project,
    '--configuration', 'Release',
    '--no-build',
    '--',
    '--packages-root', [System.IO.Path]::GetFullPath($PackagesRoot),
    '--stage-root', [System.IO.Path]::GetFullPath($StageRoot),
    '--spec', [System.IO.Path]::GetFullPath($SpecPath),
    '--distributions', [System.IO.Path]::GetFullPath($distributionManifestPath),
    '--repository-root', $repositoryRoot)
if (-not [string]::IsNullOrWhiteSpace($ReportPath)) {
    $arguments += @('--report', [System.IO.Path]::GetFullPath($ReportPath))
}

$verifyLog = Join-Path $repositoryRoot 'temp\packaging\logs\package-verifier-run.log'
Invoke-LoggedNativeCommand `
    -FilePath $DotNetExecutable `
    -ArgumentList $arguments `
    -LogPath $verifyLog `
    -FailureMessage 'Package layout/shared-assembly compatibility tests failed'

Write-Host 'Package tests passed: layout, product-exclusive embedded archives, exact SHA/size pins, ZIP safety, KoreanTMY 80/75 coverage, EnergyPlus license identity, no expanded EP/EPW or Python, shared identity, and versions.'
