[CmdletBinding()]
param(
    [string]$SourceDir,
    [string]$TargetDir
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

$resolvedSource = if ([string]::IsNullOrWhiteSpace($SourceDir)) {
    Resolve-NormalizedPath -PathValue (Join-Path $repoRoot 'SosenProgrammerV2_V02.261104') -BaseDir $repoRoot
} else {
    Resolve-NormalizedPath -PathValue $SourceDir -BaseDir (Get-Location).Path
}

$resolvedTarget = if ([string]::IsNullOrWhiteSpace($TargetDir)) {
    Resolve-NormalizedPath -PathValue (Join-Path $repoRoot 'vendors\sosen') -BaseDir $repoRoot
} else {
    if ($TargetDir.Trim() -match '^[A-Za-z]:[\\/]*$') {
        [Console]::Error.WriteLine("ERROR: TargetDir cannot be a drive root: '$TargetDir'")
        exit 1
    }

    Resolve-NormalizedPath -PathValue $TargetDir -BaseDir (Get-Location).Path
}

$targetRoot = [System.IO.Path]::GetPathRoot($resolvedTarget)
if ([string]::IsNullOrWhiteSpace($resolvedTarget) -or
    [string]::IsNullOrEmpty($targetRoot) -or
    $resolvedTarget.TrimEnd('\', '/').Equals($targetRoot.TrimEnd('\', '/'), [System.StringComparison]::OrdinalIgnoreCase)) {
    [Console]::Error.WriteLine("ERROR: TargetDir cannot be a drive or filesystem root: '$resolvedTarget'")
    exit 1
}

$normalizedRepoRoot = $repoRoot.TrimEnd('\', '/')
if (Test-IsSameOrAncestor -Candidate $resolvedTarget -Descendant $normalizedRepoRoot) {
    [Console]::Error.WriteLine("ERROR: TargetDir cannot be the repository root or an ancestor of it: '$resolvedTarget'")
    exit 1
}

if (Test-PathOverlap -PathA $resolvedTarget -PathB $resolvedSource) {
    [Console]::Error.WriteLine("ERROR: TargetDir '$resolvedTarget' overlaps SourceDir '$resolvedSource'.")
    exit 1
}

$protectedDirs = @(
    (Join-Path $normalizedRepoRoot 'SosenProgrammerV2_V02.261104'),
    (Join-Path $normalizedRepoRoot 'T4TP'),
    (Join-Path $normalizedRepoRoot 'Inventronics-Multi-Programmer-Setup-1-1'),
    (Join-Path $normalizedRepoRoot 'src'),
    (Join-Path $normalizedRepoRoot 'tests'),
    (Join-Path $normalizedRepoRoot 'scripts'),
    (Join-Path $normalizedRepoRoot 'docs'),
    (Join-Path $normalizedRepoRoot '.git')
)

foreach ($protectedDir in $protectedDirs) {
    if (Test-PathOverlap -PathA $resolvedTarget -PathB $protectedDir) {
        [Console]::Error.WriteLine("ERROR: TargetDir '$resolvedTarget' overlaps protected directory '$protectedDir'.")
        exit 1
    }
}

if (-not (Test-Path -LiteralPath $resolvedSource -PathType Container)) {
    [Console]::Error.WriteLine("ERROR: Sosen vendor source directory not found: '$resolvedSource'")
    exit 1
}

$requiredSourceSubdirs = @(
    'DllExport\bin',
    'DllExport\DBase',
    'DllExport\NtcMappingsProto2',
    'DllExport\OtpMappings',
    'DllExport\OtpMappingsProto2',
    'DllExport\TrMappings',
    'Config',
    'Library'
)

foreach ($relSubdir in $requiredSourceSubdirs) {
    $fullSubdir = Join-Path $resolvedSource $relSubdir
    if (-not (Test-Path -LiteralPath $fullSubdir -PathType Container)) {
        [Console]::Error.WriteLine("ERROR: Expected vendor subdirectory missing: '$fullSubdir'")
        exit 1
    }
}

$sourceFfeig = Join-Path $resolvedSource 'Config\Ffeig.ini'
if (-not (Test-Path -LiteralPath $sourceFfeig -PathType Leaf)) {
    [Console]::Error.WriteLine("ERROR: Expected FEIG config missing in source: '$sourceFfeig'")
    exit 1
}

function Test-ExcludedVendorFile {
    param([Parameter(Mandatory = $true)][string]$FileName)

    $excludedPatterns = @(
        'SsUpdate.*',
        'qrencode.*',
        'vld_x86.dll',
        'vld.*',
        '*.lib'
    )

    foreach ($pattern in $excludedPatterns) {
        if ($FileName -like $pattern) {
            return $true
        }
    }

    return $false
}

function Copy-FilteredDirectory {
    param(
        [Parameter(Mandatory = $true)][string]$SrcDir,
        [Parameter(Mandatory = $true)][string]$DstDir,
        [string]$ExtensionFilter
    )

    if (-not (Test-Path -LiteralPath $DstDir -PathType Container)) {
        [void][System.IO.Directory]::CreateDirectory($DstDir)
    }

    $copied = 0
    $files = Get-ChildItem -LiteralPath $SrcDir -File
    foreach ($file in $files) {
        if ($ExtensionFilter -and ($file.Extension -ine $ExtensionFilter)) {
            continue
        }

        if (Test-ExcludedVendorFile -FileName $file.Name) {
            continue
        }

        $destPath = Join-Path $DstDir $file.Name
        [System.IO.File]::Copy($file.FullName, $destPath, $true)
        $copied++
    }

    return $copied
}

if (Test-Path -LiteralPath $resolvedTarget) {
    Remove-Item -LiteralPath $resolvedTarget -Recurse -Force
}

[void][System.IO.Directory]::CreateDirectory($resolvedTarget)

$totalCopied = 0

# 1. Stage native runtime DLLs from DllExport\bin\ directly into <TargetDir>\ root
$totalCopied += Copy-FilteredDirectory `
    -SrcDir (Join-Path $resolvedSource 'DllExport\bin') `
    -DstDir $resolvedTarget `
    -ExtensionFilter '.dll'

# 2. Preserve relative DllExport\* subdirectories expected by Programmer3.dll
$dllExportDirs = @(
    'DllExport\DBase',
    'DllExport\NtcMappingsProto2',
    'DllExport\OtpMappings',
    'DllExport\OtpMappingsProto2',
    'DllExport\TrMappings'
)

foreach ($relDir in $dllExportDirs) {
    $totalCopied += Copy-FilteredDirectory `
        -SrcDir (Join-Path $resolvedSource $relDir) `
        -DstDir (Join-Path $resolvedTarget $relDir)
}

# 3. Stage Config\ and duplicate Ffeig.ini -> CfgFeig.ini in staged target only
$targetConfigDir = Join-Path $resolvedTarget 'Config'
$totalCopied += Copy-FilteredDirectory `
    -SrcDir (Join-Path $resolvedSource 'Config') `
    -DstDir $targetConfigDir

$targetCfgFeig = Join-Path $targetConfigDir 'CfgFeig.ini'
[System.IO.File]::Copy($sourceFfeig, $targetCfgFeig, $true)
$totalCopied++

# 4. Stage Library\ runtime assets (excluding SsUpdate.*, qrencode.*, vld*, *.lib)
$totalCopied += Copy-FilteredDirectory `
    -SrcDir (Join-Path $resolvedSource 'Library') `
    -DstDir (Join-Path $resolvedTarget 'Library')

# Verify critical staged files exist and excluded artifacts are absent
$requiredStagedFiles = @(
    'Programmer3.dll',
    'sqlite3mc.dll',
    'StdHv.dll',
    'StdLibCurl.dll',
    'Config\Config.ini',
    'Config\Version.ini',
    'Config\Ffeig.ini',
    'Config\CfgFeig.ini',
    'Library\feusb.dll',
    'Library\CfgSerial.dll',
    'Library\CommReadDrv.dll',
    'Library\CommWriteDrv.dll',
    'Library\Empty.db',
    'Library\log.db',
    'DllExport\DBase\DBase_N1.db'
)

foreach ($relFile in $requiredStagedFiles) {
    $fullStagedFile = Join-Path $resolvedTarget $relFile
    if (-not (Test-Path -LiteralPath $fullStagedFile -PathType Leaf)) {
        [Console]::Error.WriteLine("ERROR: Verification failed; expected staged file missing: '$fullStagedFile'")
        exit 1
    }
}

$excludedLeaks = Get-ChildItem -LiteralPath $resolvedTarget -Recurse -File | Where-Object {
    Test-ExcludedVendorFile -FileName $_.Name
}

if ($excludedLeaks) {
    $leakNames = ($excludedLeaks | Select-Object -ExpandProperty Name) -join ', '
    [Console]::Error.WriteLine("ERROR: Excluded files leaked into staged target: $leakNames")
    exit 1
}

Write-Output "Staged $totalCopied Sosen runtime files into '$resolvedTarget' (including Config\CfgFeig.ini)."
