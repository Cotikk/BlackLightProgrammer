[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$OutputDir,
    [string]$Version
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))

function Resolve-NormalizedPath {
    param(
        [Parameter(Mandatory = $true)][string]$PathValue,
        [Parameter(Mandatory = $true)][string]$BaseDir
    )

    $full = if ([System.IO.Path]::IsPathRooted($PathValue)) {
        [System.IO.Path]::GetFullPath($PathValue)
    } else {
        [System.IO.Path]::GetFullPath((Join-Path $BaseDir $PathValue))
    }

    $root = [System.IO.Path]::GetPathRoot($full)
    if (-not [string]::IsNullOrEmpty($root) -and
        $full.TrimEnd('\', '/').Equals($root.TrimEnd('\', '/'), [System.StringComparison]::OrdinalIgnoreCase)) {
        return $root
    }

    return $full.TrimEnd('\', '/')
}

function Test-PathOverlap {
    param(
        [Parameter(Mandatory = $true)][string]$PathA,
        [Parameter(Mandatory = $true)][string]$PathB
    )

    $normA = $PathA.TrimEnd('\', '/')
    $normB = $PathB.TrimEnd('\', '/')

    if ($normA.Equals($normB, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $true
    }

    $prefixA = $normA + [System.IO.Path]::DirectorySeparatorChar
    $prefixB = $normB + [System.IO.Path]::DirectorySeparatorChar

    return $normA.StartsWith($prefixB, [System.StringComparison]::OrdinalIgnoreCase) -or
           $normB.StartsWith($prefixA, [System.StringComparison]::OrdinalIgnoreCase)
}

function Test-IsSameOrAncestor {
    param(
        [Parameter(Mandatory = $true)][string]$Candidate,
        [Parameter(Mandatory = $true)][string]$Descendant
    )

    $normCandidate = $Candidate.TrimEnd('\', '/')
    $normDescendant = $Descendant.TrimEnd('\', '/')

    if ($normCandidate.Equals($normDescendant, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $true
    }

    $candidatePrefix = $normCandidate + [System.IO.Path]::DirectorySeparatorChar
    return $normDescendant.StartsWith($candidatePrefix, [System.StringComparison]::OrdinalIgnoreCase)
}

$resolvedOutput = if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    Resolve-NormalizedPath -PathValue (Join-Path $repoRoot 'dist\BlackLightProgrammer') -BaseDir $repoRoot
} else {
    if ($OutputDir.Trim() -match '^[A-Za-z]:[\\/]*$') {
        [Console]::Error.WriteLine("ERROR: OutputDir cannot be a drive root: '$OutputDir'")
        exit 1
    }

    Resolve-NormalizedPath -PathValue $OutputDir -BaseDir (Get-Location).Path
}

$outputRoot = [System.IO.Path]::GetPathRoot($resolvedOutput)
if ([string]::IsNullOrWhiteSpace($resolvedOutput) -or
    [string]::IsNullOrEmpty($outputRoot) -or
    $resolvedOutput.TrimEnd('\', '/').Equals($outputRoot.TrimEnd('\', '/'), [System.StringComparison]::OrdinalIgnoreCase)) {
    [Console]::Error.WriteLine("ERROR: OutputDir cannot be a drive or filesystem root: '$resolvedOutput'")
    exit 1
}

$normalizedRepoRoot = $repoRoot.TrimEnd('\', '/')
if (Test-IsSameOrAncestor -Candidate $resolvedOutput -Descendant $normalizedRepoRoot) {
    [Console]::Error.WriteLine("ERROR: OutputDir cannot be the repository root or an ancestor of it: '$resolvedOutput'")
    exit 1
}

$protectedDirs = @(
    (Join-Path $normalizedRepoRoot 'SosenProgrammerV2_V02.261104'),
    (Join-Path $normalizedRepoRoot 'T4TP'),
    (Join-Path $normalizedRepoRoot 'Inventronics-Multi-Programmer-Setup-1-1'),
    (Join-Path $normalizedRepoRoot 'Tridonic'),
    (Join-Path $normalizedRepoRoot 'src'),
    (Join-Path $normalizedRepoRoot 'tests'),
    (Join-Path $normalizedRepoRoot 'scripts'),
    (Join-Path $normalizedRepoRoot 'docs'),
    (Join-Path $normalizedRepoRoot '.git')
)

foreach ($protectedDir in $protectedDirs) {
    if (Test-PathOverlap -PathA $resolvedOutput -PathB $protectedDir) {
        [Console]::Error.WriteLine("ERROR: OutputDir '$resolvedOutput' overlaps protected directory '$protectedDir'.")
        exit 1
    }
}

# Ensure .NET x64 and x86 tools/runtimes from user-local install are discoverable if present.
$localDotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet'
if ((Test-Path -LiteralPath $localDotnet -PathType Container) -and
    ($env:PATH -notlike "*$localDotnet*")) {
    $env:PATH = "$localDotnet;$env:PATH"
}

$localDotnetX86 = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet-x86'
if ([string]::IsNullOrWhiteSpace($env:DOTNET_ROOT_X86) -and
    (Test-Path -LiteralPath $localDotnetX86 -PathType Container)) {
    $env:DOTNET_ROOT_X86 = $localDotnetX86
}

if (Test-Path -LiteralPath $resolvedOutput) {
    Write-Output "Cleaning existing output directory '$resolvedOutput'..."
    Remove-Item -LiteralPath $resolvedOutput -Recurse -Force
}

[void][System.IO.Directory]::CreateDirectory($resolvedOutput)

$appProject = Join-Path $normalizedRepoRoot 'src\BlackLightProgrammer.App\BlackLightProgrammer.App.csproj'
$sosenProject = Join-Path $normalizedRepoRoot 'src\BlackLightProgrammer.Adapter.Sosen\BlackLightProgrammer.Adapter.Sosen.csproj'
$t4tpProject = Join-Path $normalizedRepoRoot 'src\BlackLightProgrammer.Adapter.T4TP\BlackLightProgrammer.Adapter.T4TP.csproj'
$multiProgProject = Join-Path $normalizedRepoRoot 'src\BlackLightProgrammer.Adapter.MultiProg\BlackLightProgrammer.Adapter.MultiProg.csproj'
$tridonicProject = Join-Path $normalizedRepoRoot 'src\BlackLightProgrammer.Adapter.Tridonic\BlackLightProgrammer.Adapter.Tridonic.csproj'

$adaptersOutput = Join-Path $resolvedOutput 'adapters'
$sosenVendorOutput = Join-Path $resolvedOutput 'vendors\sosen'
$t4tpVendorOutput = Join-Path $resolvedOutput 'vendors\t4tp'
$multiProgVendorOutput = Join-Path $resolvedOutput 'vendors\multiprog'
$tridonicVendorOutput = Join-Path $resolvedOutput 'vendors\tridonic'

$commonPublishProps = @(
    '-p:DebugType=None',
    '-p:DebugSymbols=false',
    '-p:SatelliteResourceLanguages=en'
)

$resolvedVersion = if (-not [string]::IsNullOrWhiteSpace($Version)) {
    $Version.Trim().TrimStart('v', 'V')
} else {
    $propsPath = Join-Path $normalizedRepoRoot 'Directory.Build.props'
    if (Test-Path -LiteralPath $propsPath -PathType Leaf) {
        [xml]$propsXml = Get-Content -LiteralPath $propsPath
        $propsVer = $propsXml.Project.PropertyGroup.Version
        if (-not [string]::IsNullOrWhiteSpace($propsVer)) { $propsVer.Trim().TrimStart('v', 'V') } else { '0.1.0' }
    } else {
        '0.1.0'
    }
}

$asmVer = ($resolvedVersion -split '-')[0] + '.0'
$commonPublishProps += @(
    "-p:Version=$resolvedVersion",
    "-p:AssemblyVersion=$asmVer",
    "-p:FileVersion=$asmVer",
    "-p:InformationalVersion=$resolvedVersion"
)

Write-Output "Publishing BlackLightProgrammer.App ($Configuration, win-x64, self-contained)..."
dotnet publish $appProject -c $Configuration -r win-x64 --self-contained true @commonPublishProps -o $resolvedOutput
if ($LASTEXITCODE -ne 0) {
    [Console]::Error.WriteLine("ERROR: dotnet publish failed for BlackLightProgrammer.App (exit code $LASTEXITCODE).")
    exit $LASTEXITCODE
}

Write-Output "Publishing BlackLightProgrammer.Adapter.Sosen ($Configuration, win-x86, shared runtime)..."
dotnet publish $sosenProject -c $Configuration -r win-x86 --self-contained true @commonPublishProps -o $adaptersOutput
if ($LASTEXITCODE -ne 0) {
    [Console]::Error.WriteLine("ERROR: dotnet publish failed for BlackLightProgrammer.Adapter.Sosen (exit code $LASTEXITCODE).")
    exit $LASTEXITCODE
}

Write-Output "Publishing BlackLightProgrammer.Adapter.MultiProg ($Configuration, win-x86, shared runtime)..."
dotnet publish $multiProgProject -c $Configuration -r win-x86 --self-contained true @commonPublishProps -o $adaptersOutput
if ($LASTEXITCODE -ne 0) {
    [Console]::Error.WriteLine("ERROR: dotnet publish failed for BlackLightProgrammer.Adapter.MultiProg (exit code $LASTEXITCODE).")
    exit $LASTEXITCODE
}

Write-Output "Publishing BlackLightProgrammer.Adapter.Tridonic ($Configuration, win-x86, shared runtime)..."
dotnet publish $tridonicProject -c $Configuration -r win-x86 --self-contained true @commonPublishProps -o $adaptersOutput
if ($LASTEXITCODE -ne 0) {
    [Console]::Error.WriteLine("ERROR: dotnet publish failed for BlackLightProgrammer.Adapter.Tridonic (exit code $LASTEXITCODE).")
    exit $LASTEXITCODE
}

# Publish T4TP LAST into the shared adapters folder so net8.0-windows + AspNetCore + WPF runtime is complete.
Write-Output "Publishing BlackLightProgrammer.Adapter.T4TP ($Configuration, win-x86, shared runtime)..."
dotnet publish $t4tpProject -c $Configuration -r win-x86 --self-contained true @commonPublishProps -o $adaptersOutput
if ($LASTEXITCODE -ne 0) {
    [Console]::Error.WriteLine("ERROR: dotnet publish failed for BlackLightProgrammer.Adapter.T4TP (exit code $LASTEXITCODE).")
    exit $LASTEXITCODE
}

# Remove non-runtime clutter (.pdb, .xml, createdump.exe) from App and shared adapters directories only
foreach ($cleanDir in @($resolvedOutput, $adaptersOutput)) {
    if (Test-Path -LiteralPath $cleanDir -PathType Container) {
        Get-ChildItem -LiteralPath $cleanDir -File | Where-Object {
            $_.Name -eq 'createdump.exe' -or $_.Extension -in @('.pdb', '.xml')
        } | Remove-Item -Force -ErrorAction SilentlyContinue
    }
}

$stageScript = Join-Path $normalizedRepoRoot 'scripts\stage-sosen-vendor.ps1'
if (-not (Test-Path -LiteralPath $stageScript -PathType Leaf)) {
    [Console]::Error.WriteLine("ERROR: Vendor staging script not found: '$stageScript'")
    exit 1
}

Write-Output "Staging Sosen vendor runtime into '$sosenVendorOutput'..."
$global:LASTEXITCODE = 0
& $stageScript -TargetDir $sosenVendorOutput
if ($LASTEXITCODE -ne 0) {
    [Console]::Error.WriteLine("ERROR: stage-sosen-vendor.ps1 failed (exit code $LASTEXITCODE).")
    exit $LASTEXITCODE
}

$t4tpStageScript = Join-Path $normalizedRepoRoot 'scripts\stage-t4tp-vendor.ps1'
if (-not (Test-Path -LiteralPath $t4tpStageScript -PathType Leaf)) {
    [Console]::Error.WriteLine("ERROR: T4TP vendor staging script not found: '$t4tpStageScript'")
    exit 1
}

Write-Output "Staging T4TP vendor runtime into '$t4tpVendorOutput'..."
$global:LASTEXITCODE = 0
& $t4tpStageScript -TargetDir $t4tpVendorOutput
if ($LASTEXITCODE -ne 0) {
    [Console]::Error.WriteLine("ERROR: stage-t4tp-vendor.ps1 failed (exit code $LASTEXITCODE).")
    exit $LASTEXITCODE
}

$multiProgStageScript = Join-Path $normalizedRepoRoot 'scripts\stage-multiprog-vendor.ps1'
if (-not (Test-Path -LiteralPath $multiProgStageScript -PathType Leaf)) {
    [Console]::Error.WriteLine("ERROR: MultiProg vendor staging script not found: '$multiProgStageScript'")
    exit 1
}

Write-Output "Staging MultiProg vendor runtime into '$multiProgVendorOutput'..."
$global:LASTEXITCODE = 0
& $multiProgStageScript -TargetDir $multiProgVendorOutput
if ($LASTEXITCODE -ne 0) {
    [Console]::Error.WriteLine("ERROR: stage-multiprog-vendor.ps1 failed (exit code $LASTEXITCODE).")
    exit $LASTEXITCODE
}

$tridonicStageScript = Join-Path $normalizedRepoRoot 'scripts\stage-tridonic-vendor.ps1'
if (-not (Test-Path -LiteralPath $tridonicStageScript -PathType Leaf)) {
    [Console]::Error.WriteLine("ERROR: Tridonic vendor staging script not found: '$tridonicStageScript'")
    exit 1
}

Write-Output "Staging Tridonic vendor runtime into '$tridonicVendorOutput'..."
$global:LASTEXITCODE = 0
& $tridonicStageScript -TargetDir $tridonicVendorOutput
if ($LASTEXITCODE -ne 0) {
    [Console]::Error.WriteLine("ERROR: stage-tridonic-vendor.ps1 failed (exit code $LASTEXITCODE).")
    exit $LASTEXITCODE
}

$requiredOutputs = @(
    'BlackLightProgrammer.App.exe',
    'coreclr.dll',
    'adapters\BlackLightProgrammer.Adapter.Sosen.exe',
    'adapters\BlackLightProgrammer.Adapter.T4TP.exe',
    'adapters\BlackLightProgrammer.Adapter.MultiProg.exe',
    'adapters\BlackLightProgrammer.Adapter.Tridonic.exe',
    'adapters\coreclr.dll',
    'vendors\sosen\Programmer3.dll',
    'vendors\sosen\Config\CfgFeig.ini',
    'vendors\sosen\DllExport\DBase\DBase_N1.db',
    'vendors\t4tp\prog\ProgrammingAPI.dll',
    'vendors\t4tp\onprem\data\ddstoredatabase.db',
    'vendors\t4tp\onprem\t4tapi\t4tapi.dll',
    'vendors\t4tp\onprem\ddstoreapi\DDStoreApi.dll',
    'vendors\t4tp\onprem\ddf2ffconverter\python.exe',
    'vendors\multiprog\multiprog-catalog.json',
    'vendors\multiprog\ProductName\Intelligent Driver\Communication.dll',
    'vendors\tridonic\DeviceServiceData.dll',
    'vendors\tridonic\Common.CompanionSuite.dll',
    'vendors\tridonic\TridonicNfcServices.dll',
    'vendors\tridonic\fedm.dll',
    'vendors\tridonic\feusb.dll'
)

foreach ($relPath in $requiredOutputs) {
    $fullPath = Join-Path $resolvedOutput $relPath
    if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) {
        [Console]::Error.WriteLine("ERROR: Post-publish verification failed; missing expected file '$fullPath'.")
        exit 1
    }
}

$excludedT4tFe = Join-Path $resolvedOutput 'vendors\t4tp\onprem\t4tfe'
if (Test-Path -LiteralPath $excludedT4tFe) {
    [Console]::Error.WriteLine("ERROR: Post-publish verification failed; excluded t4tfe directory found at '$excludedT4tFe'.")
    exit 1
}

# Generate update-manifest.json for delta update verification
Write-Output "Generating update-manifest.json (v$resolvedVersion)..."
$manifestFileName = 'update-manifest.json'
$manifestPath = Join-Path $resolvedOutput $manifestFileName
if (Test-Path -LiteralPath $manifestPath) {
    Remove-Item -LiteralPath $manifestPath -Force
}

$resolvedOutputPrefix = $resolvedOutput.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
$appFilesMap = [System.Collections.Generic.SortedDictionary[string, string]]::new([System.StringComparer]::Ordinal)
$runtimeLines = New-Object System.Collections.Generic.List[string]
$vendorLines = New-Object System.Collections.Generic.List[string]

$sha256 = [System.Security.Cryptography.SHA256]::Create()
try {
    foreach ($file in Get-ChildItem -LiteralPath $resolvedOutput -Recurse -File) {
        if ($file.Name.Equals($manifestFileName, [System.StringComparison]::OrdinalIgnoreCase)) {
            continue
        }

        $relNative = $file.FullName.Substring($resolvedOutputPrefix.Length)
        $relForward = $relNative.Replace('\', '/')

        $fs = [System.IO.File]::OpenRead($file.FullName)
        try {
            $hashBytes = $sha256.ComputeHash($fs)
        }
        finally {
            $fs.Dispose()
        }
        $shaHex = [System.BitConverter]::ToString($hashBytes).Replace('-', '').ToLowerInvariant()

        if ($relForward.StartsWith('vendors/', [System.StringComparison]::OrdinalIgnoreCase)) {
            $vendorLines.Add("${relForward}:${shaHex}")
        }
        elseif ($file.Name.StartsWith('BlackLightProgrammer.', [System.StringComparison]::OrdinalIgnoreCase)) {
            $appFilesMap[$relForward] = $shaHex
        }
        else {
            $runtimeLines.Add("${relForward}:${shaHex}")
        }
    }

    $runtimeLines.Sort([System.StringComparer]::Ordinal)
    $vendorLines.Sort([System.StringComparer]::Ordinal)

    $runtimeFingerprint = [System.BitConverter]::ToString(
        $sha256.ComputeHash([System.Text.Encoding]::UTF8.GetBytes(($runtimeLines -join "`n")))
    ).Replace('-', '').ToLowerInvariant()

    $vendorsFingerprint = [System.BitConverter]::ToString(
        $sha256.ComputeHash([System.Text.Encoding]::UTF8.GetBytes(($vendorLines -join "`n")))
    ).Replace('-', '').ToLowerInvariant()
}
finally {
    $sha256.Dispose()
}

$orderedAppFiles = [ordered]@{}
foreach ($kv in $appFilesMap.GetEnumerator()) {
    $orderedAppFiles[$kv.Key] = $kv.Value
}

$manifestObj = [ordered]@{
    schemaVersion      = 1
    version            = $resolvedVersion
    runtimeFingerprint = $runtimeFingerprint
    vendorsFingerprint = $vendorsFingerprint
    appUpdateAssetName = "BlackLightProgrammer-v${resolvedVersion}-app-update.zip"
    fullAssetName      = "BlackLightProgrammer-v${resolvedVersion}-win-x64-full.zip"
    appFiles           = $orderedAppFiles
}

$manifestJson = $manifestObj | ConvertTo-Json -Depth 4
[System.IO.File]::WriteAllText($manifestPath, $manifestJson, (New-Object System.Text.UTF8Encoding($false)))

$stats = Get-ChildItem -LiteralPath $resolvedOutput -Recurse -File | Measure-Object -Property Length -Sum
$totalMb = [Math]::Round($stats.Sum / 1MB, 1)
Write-Output "Standalone publish succeeded: '$resolvedOutput' ($totalMb MB, $($stats.Count) files, $($orderedAppFiles.Count) app delta files)"
