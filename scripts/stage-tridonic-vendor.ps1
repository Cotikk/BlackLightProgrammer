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
    Resolve-NormalizedPath -PathValue (Join-Path $repoRoot 'Tridonic') -BaseDir $repoRoot
} else {
    Resolve-NormalizedPath -PathValue $SourceDir -BaseDir (Get-Location).Path
}

$resolvedTarget = if ([string]::IsNullOrWhiteSpace($TargetDir)) {
    Resolve-NormalizedPath -PathValue (Join-Path $repoRoot 'vendors\tridonic') -BaseDir $repoRoot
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
    (Join-Path $normalizedRepoRoot 'Tridonic'),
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
    [Console]::Error.WriteLine("ERROR: Tridonic source directory not found at '$resolvedSource'.")
    exit 1
}

$allowedRuntimeDlls = @(
    # FEIG OBID / FEDM native + managed
    'fedm.dll',
    'fedm-c-api.dll',
    'fedm-cs-net48.dll',
    'fedm-funit.dll',
    'fedm-funit-c-api.dll',
    'fedm-funit-cs-net48.dll',
    'fedm-service.dll',
    'fedm-service-c-api.dll',
    'fedm-service-cs-net48.dll',
    'feusb.dll',
    'fecom.dll',
    'feble.dll',
    'feisp.dll',
    'feudp.dll',

    # Tridonic NFC / Tag layers
    'TridonicNfcServices.dll',
    'TagServices.dll',
    'TridonicTag.dll',
    'TridonicTagCore.dll',
    'TridonicTagProcedures.dll',
    'TridonicContext.dll',

    # Tridonic Data / FileIO / Security / CompanionSuite layers
    'Common.CompanionSuite.dll',
    'Common.Enum.dll',
    'common.security.dll',
    'Common.Security.Management.dll',
    'Keychain.dll',
    'FileIOCore.dll',
    'FileIOServices.dll',
    'DeviceServiceData.dll',
    'TridonicDataServices.dll',
    'TridonicDataValidation.dll',
    'ViewModelsDeviceDataAgent.dll',
    'ViewModelsGenerator.dll',

    # Third-party managed dependencies (intentionally excluding .NET Framework netstandard.dll / System.* facades)
    'AutoMapper.dll',
    'ICSharpCode.SharpZipLib.dll',
    'Newtonsoft.Json.dll',
    'Microsoft.Bcl.AsyncInterfaces.dll',
    'Microsoft.Extensions.DependencyInjection.Abstractions.dll',
    'Microsoft.Extensions.DependencyInjection.dll',
    'Microsoft.Win32.Registry.dll',
    'System.Runtime.CompilerServices.Unsafe.dll',
    'System.ComponentModel.Annotations.dll',
    'System.Threading.Tasks.Extensions.dll'
)

$tempRoot = $null
$installDir = $null

try {
    # Layout A: Already unpacked or installed companionSUITE directory
    $directCommon = Join-Path $resolvedSource 'Common.CompanionSuite.dll'
    $directData = Join-Path $resolvedSource 'DeviceServiceData.dll'
    if ((Test-Path -LiteralPath $directCommon -PathType Leaf) -and
        (Test-Path -LiteralPath $directData -PathType Leaf)) {
        $installDir = $resolvedSource
        Write-Output "Using existing Tridonic directory '$installDir'..."
    }
    else {
        # Layout B: WiX Burn installer companionsuite_setup_*.exe
        $installer = Get-ChildItem -LiteralPath $resolvedSource -Filter 'companionsuite_setup*.exe' -File -ErrorAction SilentlyContinue |
            Sort-Object Name -Descending |
            Select-Object -First 1

        if ($null -eq $installer) {
            [Console]::Error.WriteLine("ERROR: Neither Common.CompanionSuite.dll/DeviceServiceData.dll nor companionsuite_setup*.exe found in '$resolvedSource'.")
            exit 1
        }

        Write-Output "Extracting WiX Burn bundle '$($installer.FullName)'..."
        $tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("blp-tridonic-extract-" + [Guid]::NewGuid().ToString('N'))
        $attachedCab = Join-Path $tempRoot 'attached.cab'
        $cabExtractDir = Join-Path $tempRoot 'cab'
        $msiExtractDir = Join-Path $tempRoot 'msi_layout'
        [void][System.IO.Directory]::CreateDirectory($cabExtractDir)
        [void][System.IO.Directory]::CreateDirectory($msiExtractDir)

        # Carve payload starting at the second MSCF signature (after offset 500000)
        $fs = [System.IO.File]::OpenRead($installer.FullName)
        try {
            $searchStart = [int64]500000
            if ($fs.Length -le $searchStart) {
                throw "Installer file is unexpectedly small ($($fs.Length) bytes)."
            }

            $fs.Seek($searchStart, [System.IO.SeekOrigin]::Begin) | Out-Null
            $probeBuf = New-Object byte[] (512 * 1024)
            $bytesRead = $fs.Read($probeBuf, 0, $probeBuf.Length)
            $mscfOffset = -1
            for ($i = 0; $i -le $bytesRead - 4; $i++) {
                if ($probeBuf[$i] -eq 0x4D -and
                    $probeBuf[$i + 1] -eq 0x53 -and
                    $probeBuf[$i + 2] -eq 0x43 -and
                    $probeBuf[$i + 3] -eq 0x46) {
                    $mscfOffset = $searchStart + $i
                    break
                }
            }

            if ($mscfOffset -lt 0) {
                throw "Could not locate attached WiX Burn CAB (second MSCF header) in '$($installer.FullName)'."
            }

            $fs.Seek($mscfOffset, [System.IO.SeekOrigin]::Begin) | Out-Null
            $outFs = [System.IO.File]::Open($attachedCab, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
            try {
                $fs.CopyTo($outFs, 1024 * 1024)
            }
            finally {
                $outFs.Dispose()
            }
        }
        finally {
            $fs.Dispose()
        }

        # Extract attached.cab (prefer 7z.exe, fall back to Windows expand.exe)
        $sevenZip = @(
            (Get-Command '7z' -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source),
            'C:\Program Files\7-Zip\7z.exe',
            'C:\Program Files (x86)\7-Zip\7z.exe'
        ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1

        if ($null -ne $sevenZip) {
            $global:LASTEXITCODE = 0
            & $sevenZip x -y "-o$cabExtractDir" $attachedCab 'a11' | Out-Null
            if ($LASTEXITCODE -ne 0) {
                throw "7z extraction of attached.cab failed (exit code $LASTEXITCODE)."
            }
        }
        else {
            $global:LASTEXITCODE = 0
            & expand.exe $attachedCab -F:a11 $cabExtractDir | Out-Null
            if ($LASTEXITCODE -ne 0) {
                throw "expand.exe extraction of attached.cab failed (exit code $LASTEXITCODE)."
            }
        }

        $msiSource = Join-Path $cabExtractDir 'a11'
        if (-not (Test-Path -LiteralPath $msiSource -PathType Leaf)) {
            throw "Extracted MSI payload 'a11' not found in '$cabExtractDir'."
        }

        $msiFile = Join-Path $tempRoot 'companionSUITE_Msi.msi'
        [System.IO.File]::Copy($msiSource, $msiFile, $true)

        Write-Output "Performing administrative unpack of companionSUITE_Msi.msi..."
        $proc = Start-Process -FilePath 'msiexec.exe' -ArgumentList @('/a', "`"$msiFile`"", '/qn', "TARGETDIR=`"$msiExtractDir`"") -Wait -PassThru
        if ($proc.ExitCode -ne 0) {
            throw "msiexec administrative unpack failed (exit code $($proc.ExitCode))."
        }

        $installDir = Join-Path $msiExtractDir 'PFiles\Tridonic\Installdir'
        if (-not (Test-Path -LiteralPath $installDir -PathType Container)) {
            throw "Expected install directory missing after MSI unpack: '$installDir'."
        }
    }

    if (Test-Path -LiteralPath $resolvedTarget) {
        Remove-Item -LiteralPath $resolvedTarget -Recurse -Force
    }
    [void][System.IO.Directory]::CreateDirectory($resolvedTarget)

    $copiedCount = 0
    foreach ($dllName in $allowedRuntimeDlls) {
        $srcFile = Join-Path $installDir $dllName
        if (-not (Test-Path -LiteralPath $srcFile -PathType Leaf)) {
            Write-Output "  [skip optional missing] $dllName"
            continue
        }

        $dstFile = Join-Path $resolvedTarget $dllName
        [System.IO.File]::Copy($srcFile, $dstFile, $true)
        $copiedCount++
    }

    Get-ChildItem -LiteralPath $resolvedTarget -Recurse -File -Include '*.dll', '*.exe' |
        Unblock-File -ErrorAction SilentlyContinue
}
finally {
    if ($null -ne $tempRoot -and (Test-Path -LiteralPath $tempRoot)) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

$requiredStagedFiles = @(
    'DeviceServiceData.dll',
    'Common.CompanionSuite.dll',
    'TridonicNfcServices.dll',
    'FileIOServices.dll',
    'Keychain.dll',
    'ViewModelsDeviceDataAgent.dll',
    'fedm.dll',
    'fedm-cs-net48.dll',
    'feusb.dll'
)

foreach ($relPath in $requiredStagedFiles) {
    $full = Join-Path $resolvedTarget $relPath
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
        [Console]::Error.WriteLine("ERROR: Verification failed; missing staged file '$full'.")
        exit 1
    }
}

$stats = Get-ChildItem -LiteralPath $resolvedTarget -Recurse -File | Measure-Object -Property Length -Sum
$totalMb = [Math]::Round($stats.Sum / 1MB, 1)
Write-Output "Staged $copiedCount verified Tridonic runtime DLLs ($totalMb MB) into '$resolvedTarget'."
