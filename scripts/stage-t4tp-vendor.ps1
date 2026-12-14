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
    Resolve-NormalizedPath -PathValue (Join-Path $repoRoot 'T4TP') -BaseDir $repoRoot
} else {
    Resolve-NormalizedPath -PathValue $SourceDir -BaseDir (Get-Location).Path
}

$resolvedTarget = if ([string]::IsNullOrWhiteSpace($TargetDir)) {
    Resolve-NormalizedPath -PathValue (Join-Path $repoRoot 'vendors\t4tp') -BaseDir $repoRoot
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

$installerExe = Join-Path $resolvedSource 'T4T Install.exe'
$onPremSource = Join-Path $resolvedSource 'ISSetupPrerequisites\OnPremise'

if (-not (Test-Path -LiteralPath $installerExe -PathType Leaf)) {
    [Console]::Error.WriteLine("ERROR: T4TP installer executable not found: '$installerExe'")
    exit 1
}

if (-not (Test-Path -LiteralPath $onPremSource -PathType Container)) {
    [Console]::Error.WriteLine("ERROR: T4TP OnPremise source directory not found: '$onPremSource'")
    exit 1
}

Add-Type -Language CSharp -TypeDefinition @'
using System;
using System.IO;
using System.IO.Compression;
using System.Text;

public static class T4tpInstallExtractor
{
    public static void ExtractMsiFromSetupExe(string setupExePath, string msiOutputPath)
    {
        using (var fs = File.OpenRead(setupExePath))
        using (var br = new BinaryReader(fs, Encoding.UTF8, true))
        {
            fs.Position = 0x3C;
            int peOffset = br.ReadInt32();
            fs.Position = peOffset + 6;
            ushort numSections = br.ReadUInt16();
            fs.Position = peOffset + 20;
            ushort optHeaderSize = br.ReadUInt16();
            long sectionTableOffset = peOffset + 24 + optHeaderSize;

            long overlayOffset = 0;
            for (int i = 0; i < numSections; i++)
            {
                fs.Position = sectionTableOffset + (i * 40L) + 16;
                uint sizeOfRawData = br.ReadUInt32();
                uint pointerToRawData = br.ReadUInt32();
                long end = (long)pointerToRawData + sizeOfRawData;
                if (end > overlayOffset)
                {
                    overlayOffset = end;
                }
            }

            fs.Position = overlayOffset;
            string magic = Encoding.ASCII.GetString(br.ReadBytes(14));
            if (magic != "ISSetupStream\0")
            {
                throw new InvalidDataException("Unexpected overlay header in T4T Install.exe: '" + magic + "'.");
            }

            ushort numFiles = br.ReadUInt16();
            fs.Position += 30;

            for (int i = 0; i < numFiles; i++)
            {
                uint nameLenBytes = br.ReadUInt32();
                uint flags = br.ReadUInt32();
                fs.Position += 2;
                long dataSize = br.ReadInt64();
                fs.Position += 30;

                byte[] nameBytes = br.ReadBytes((int)nameLenBytes);
                string entryName = Encoding.Unicode.GetString(nameBytes).TrimEnd('\0');
                long dataOffset = fs.Position;

                if (entryName.Equals("Tuner4TRONIC 4.msi", StringComparison.OrdinalIgnoreCase))
                {
                    if (dataSize <= 6 || dataSize > int.MaxValue)
                    {
                        throw new InvalidDataException("Unexpected compressed MSI stream size: " + dataSize);
                    }

                    byte[] encrypted = br.ReadBytes((int)dataSize);
                    byte[] seed = new byte[] { 0xEC, 0xCA, 0x79, 0xF8 };
                    byte[] nameAscii = Encoding.ASCII.GetBytes(entryName);
                    byte[] key = new byte[nameAscii.Length];
                    for (int k = 0; k < nameAscii.Length; k++)
                    {
                        key[k] = (byte)(nameAscii[k] ^ seed[k & 3]);
                    }

                    for (int j = 0; j < encrypted.Length; j++)
                    {
                        byte b = encrypted[j];
                        byte swapped = (byte)(((b >> 4) | (b << 4)) & 0xFF);
                        encrypted[j] = (byte)(swapped ^ key[(j % 1024) % key.Length]);
                    }

                    if ((encrypted[0] & 0x0F) != 8)
                    {
                        throw new InvalidDataException("Decrypted MSI payload does not begin with a zlib deflate header.");
                    }

                    using (var compressedStream = new MemoryStream(encrypted, 2, encrypted.Length - 6))
                    using (var deflate = new DeflateStream(compressedStream, CompressionMode.Decompress))
                    using (var outFs = File.Create(msiOutputPath))
                    {
                        deflate.CopyTo(outFs);
                    }

                    byte[] msiSig = new byte[8];
                    using (var checkFs = File.OpenRead(msiOutputPath))
                    {
                        int read = checkFs.Read(msiSig, 0, 8);
                        if (read < 8 ||
                            msiSig[0] != 0xD0 || msiSig[1] != 0xCF || msiSig[2] != 0x11 || msiSig[3] != 0xE0 ||
                            msiSig[4] != 0xA1 || msiSig[5] != 0xB1 || msiSig[6] != 0x1A || msiSig[7] != 0xE1)
                        {
                            throw new InvalidDataException("Extracted MSI failed OLE2 signature verification.");
                        }
                    }

                    return;
                }

                fs.Position = dataOffset + dataSize;
            }

            throw new FileNotFoundException("Tuner4TRONIC 4.msi stream not found inside T4T Install.exe.");
        }
    }
}
'@

$excludedProgFiles = @(
    'T4Tproduction.exe',
    'SimpleCurrent.exe',
    'wyUpdate.exe',
    'DaliMagicUpdater*'
)

$excludedCultureDirs = @(
    'de', 'es', 'fr', 'it', 'ja', 'ko', 'pl', 'pt', 'ru', 'zh-Hans', 'zh-Hant', 'zh-CN', 'zh-TW'
)

function Test-ExcludedProgFile {
    param([Parameter(Mandatory = $true)][string]$FileName)

    foreach ($pattern in $excludedProgFiles) {
        if ($FileName -like $pattern) {
            return $true
        }
    }

    return $false
}

function Copy-FilteredTree {
    param(
        [Parameter(Mandatory = $true)][string]$SrcDir,
        [Parameter(Mandatory = $true)][string]$DstDir,
        [string[]]$ExcludedSubdirNames = @(),
        [switch]$FilterProgExecutables
    )

    if (-not (Test-Path -LiteralPath $DstDir -PathType Container)) {
        [void][System.IO.Directory]::CreateDirectory($DstDir)
    }

    $copied = 0
    foreach ($file in Get-ChildItem -LiteralPath $SrcDir -File) {
        if ($FilterProgExecutables -and (Test-ExcludedProgFile -FileName $file.Name)) {
            continue
        }

        $destPath = Join-Path $DstDir $file.Name
        [System.IO.File]::Copy($file.FullName, $destPath, $true)
        $copied++
    }

    foreach ($dir in Get-ChildItem -LiteralPath $SrcDir -Directory) {
        if ($ExcludedSubdirNames -contains $dir.Name) {
            continue
        }

        $subDst = Join-Path $DstDir $dir.Name
        $copied += Copy-FilteredTree `
            -SrcDir $dir.FullName `
            -DstDir $subDst `
            -ExcludedSubdirNames $ExcludedSubdirNames `
            -FilterProgExecutables:$FilterProgExecutables
    }

    return $copied
}

$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("blp-t4tp-msi-" + [System.Guid]::NewGuid().ToString("N"))
$msiPath = Join-Path $tempRoot 'Tuner4TRONIC 4.msi'
$adminDir = Join-Path $tempRoot 'admin'

try {
    [void][System.IO.Directory]::CreateDirectory($tempRoot)
    [void][System.IO.Directory]::CreateDirectory($adminDir)

    Write-Output "Extracting Tuner4TRONIC 4.msi from '$installerExe'..."
    [T4tpInstallExtractor]::ExtractMsiFromSetupExe($installerExe, $msiPath)

    Write-Output "Running administrative MSI extraction (no OS install)..."
    $proc = Start-Process -FilePath 'msiexec.exe' -ArgumentList @('/a', "`"$msiPath`"", '/qn', "TARGETDIR=`"$adminDir`"") -Wait -PassThru -NoNewWindow
    if ($proc.ExitCode -ne 0) {
        [Console]::Error.WriteLine("ERROR: msiexec /a exited with code $($proc.ExitCode).")
        exit $proc.ExitCode
    }

    $apiMatch = Get-ChildItem -LiteralPath $adminDir -Recurse -File -Filter 'ProgrammingAPI.dll' | Select-Object -First 1
    if ($null -eq $apiMatch) {
        [Console]::Error.WriteLine("ERROR: ProgrammingAPI.dll not found in extracted MSI directory '$adminDir'.")
        exit 1
    }

    $progSource = $apiMatch.Directory.FullName

    if (Test-Path -LiteralPath $resolvedTarget) {
        Remove-Item -LiteralPath $resolvedTarget -Recurse -Force
    }

    $targetProg = Join-Path $resolvedTarget 'prog'
    $targetOnPrem = Join-Path $resolvedTarget 'onprem'

    $progCount = Copy-FilteredTree `
        -SrcDir $progSource `
        -DstDir $targetProg `
        -ExcludedSubdirNames $excludedCultureDirs `
        -FilterProgExecutables

    $onPremCount = 0
    $onPremItems = @('data', 'ddstoreapi', 't4tapi', 'ddf2ffconverter', 'ledmodulestoreapi', 't4ttranslation')
    foreach ($dirName in $onPremItems) {
        $srcItem = Join-Path $onPremSource $dirName
        if (Test-Path -LiteralPath $srcItem -PathType Container) {
            $excludedSubdirs = if ($dirName -eq 'ddf2ffconverter') { @('tests', '__pycache__') } else { @() }
            $onPremCount += Copy-FilteredTree `
                -SrcDir $srcItem `
                -DstDir (Join-Path $targetOnPrem $dirName) `
                -ExcludedSubdirNames $excludedSubdirs
        }
    }

    $versionFile = Join-Path $onPremSource 'VERSION'
    if (Test-Path -LiteralPath $versionFile -PathType Leaf) {
        [System.IO.File]::Copy($versionFile, (Join-Path $targetOnPrem 'VERSION'), $true)
        $onPremCount++
    }
}
finally {
    if (Test-Path -LiteralPath $tempRoot) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Get-ChildItem -LiteralPath $resolvedTarget -Recurse -File -Include '*.dll','*.exe','*.pyd' |
    Unblock-File -ErrorAction SilentlyContinue

$requiredStagedFiles = @(
    'prog\ProgrammingAPI.dll',
    'onprem\data\ddstoredatabase.db',
    'onprem\data\fea\am52320.fea',
    'onprem\t4tapi\t4tapi.dll',
    'onprem\ddstoreapi\DDStoreApi.dll',
    'onprem\ddf2ffconverter\python.exe',
    'onprem\ddf2ffconverter\ddf2ffconverter\application.py'
)

foreach ($relPath in $requiredStagedFiles) {
    $full = Join-Path $resolvedTarget $relPath
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
        [Console]::Error.WriteLine("ERROR: Verification failed; missing staged file '$full'.")
        exit 1
    }
}

if (Test-Path -LiteralPath (Join-Path $resolvedTarget 'onprem\t4tfe')) {
    [Console]::Error.WriteLine("ERROR: Excluded directory 't4tfe' leaked into staged target.")
    exit 1
}

Write-Output "Staged $progCount prog files and $onPremCount onprem files into '$resolvedTarget'."
