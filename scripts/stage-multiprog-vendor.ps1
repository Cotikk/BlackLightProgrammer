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
    Resolve-NormalizedPath -PathValue (Join-Path $repoRoot 'Inventronics-Multi-Programmer-Setup-1-1') -BaseDir $repoRoot
} else {
    Resolve-NormalizedPath -PathValue $SourceDir -BaseDir (Get-Location).Path
}

$resolvedTarget = if ([string]::IsNullOrWhiteSpace($TargetDir)) {
    Resolve-NormalizedPath -PathValue (Join-Path $repoRoot 'vendors\multiprog') -BaseDir $repoRoot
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

$installerExe = Join-Path $resolvedSource 'Inventronics Multi Programmer Setup.exe'
if (-not (Test-Path -LiteralPath $installerExe -PathType Leaf)) {
    [Console]::Error.WriteLine("ERROR: Multi Programmer installer not found at '$installerExe'.")
    exit 1
}

$extractorScript = Join-Path $PSScriptRoot 'extract-inno-557.py'
if (-not (Test-Path -LiteralPath $extractorScript -PathType Leaf)) {
    [Console]::Error.WriteLine("ERROR: Inno 5.5.7 extractor script not found at '$extractorScript'.")
    exit 1
}

$pythonCmd = Get-Command python -ErrorAction SilentlyContinue | Select-Object -First 1
$pythonExe = if ($null -ne $pythonCmd) {
    $pythonCmd.Source
} else {
    $fallbackPy = Join-Path $normalizedRepoRoot 'vendors\t4tp\onprem\ddf2ffconverter\python.exe'
    if (Test-Path -LiteralPath $fallbackPy -PathType Leaf) { $fallbackPy } else { $null }
}

if ([string]::IsNullOrWhiteSpace($pythonExe)) {
    [Console]::Error.WriteLine('ERROR: Python 3 executable not found on PATH and fallback vendors\t4tp\onprem\ddf2ffconverter\python.exe is missing.')
    exit 1
}

$tempExtract = Join-Path ([System.IO.Path]::GetTempPath()) ("blp-multiprog-extract-" + [Guid]::NewGuid().ToString('N'))

if (Test-Path -LiteralPath $resolvedTarget) {
    Remove-Item -LiteralPath $resolvedTarget -Recurse -Force
}

[void][System.IO.Directory]::CreateDirectory($resolvedTarget)
[void][System.IO.Directory]::CreateDirectory($tempExtract)

try {
    Write-Output "Extracting Multi Programmer payload into temporary staging '$tempExtract' via Inno Setup 5.5.7 extractor..."
    $global:LASTEXITCODE = 0
    & $pythonExe $extractorScript --installer $installerExe --output $tempExtract
    if ($LASTEXITCODE -ne 0) {
        [Console]::Error.WriteLine("ERROR: extract-inno-557.py failed (exit code $LASTEXITCODE).")
        exit $LASTEXITCODE
    }

    Get-ChildItem -LiteralPath $tempExtract -Recurse -File -Include '*.dll', '*.exe' |
        Unblock-File -ErrorAction SilentlyContinue

    $catalogExportPath = Join-Path $resolvedTarget 'multiprog-catalog.json'
$sysWowPs = Join-Path $env:WINDIR 'SysWOW64\WindowsPowerShell\v1.0\powershell.exe'
if (-not (Test-Path -LiteralPath $sysWowPs -PathType Leaf)) {
    [Console]::Error.WriteLine("ERROR: 32-bit Windows PowerShell not found at '$sysWowPs' (required for x86 System.Data.SQLite.dll).")
    exit 1
}

$exportScript = @'
param([string]$TargetRoot, [string]$OutJsonPath)
$ErrorActionPreference = 'Stop'
$inv = [System.Globalization.CultureInfo]::InvariantCulture
$cpDir = Join-Path $TargetRoot 'ProductName\Constant Power Drivers'
$sqliteDll = Join-Path $cpDir 'System.Data.SQLite.dll'
[System.IO.Directory]::SetCurrentDirectory($cpDir)
$sqliteAsm = [System.Reflection.Assembly]::LoadFrom($sqliteDll)
$connType = $sqliteAsm.GetType('System.Data.SQLite.SQLiteConnection')

function Read-SafeDouble {
    param([object]$Raw, [double]$Fallback = 0.0)
    if ($null -eq $Raw -or $Raw -is [DBNull]) { return $Fallback }
    if ($Raw -is [double] -or $Raw -is [float] -or $Raw -is [decimal] -or
        $Raw -is [byte] -or $Raw -is [int16] -or $Raw -is [int32] -or $Raw -is [int64]) {
        $num = [Convert]::ToDouble($Raw, $inv)
        if (-not [double]::IsNaN($num) -and -not [double]::IsInfinity($num)) {
            return $num
        }
        return $Fallback
    }
    $s = ($Raw.ToString()).Trim()
    if ([string]::IsNullOrWhiteSpace($s)) { return $Fallback }
    $first = ($s -split ';')[0].Trim()
    if ($first -match ',' -and $first -notmatch '\.') {
        $commaParts = $first -split ','
        if ($commaParts.Count -eq 2 -and $commaParts[1].Length -le 4) {
            $first = "$($commaParts[0]).$($commaParts[1])"
        } else {
            $first = $commaParts[0].Trim()
        }
    }
    $val = 0.0
    if ([double]::TryParse($first, [System.Globalization.NumberStyles]::Float, $inv, [ref]$val) -and -not [double]::IsNaN($val) -and -not [double]::IsInfinity($val)) {
        return $val
    }
    return $Fallback
}

function Read-SafeBool {
    param([object]$Raw, [bool]$Fallback = $false)
    if ($null -eq $Raw -or $Raw -is [DBNull]) { return $Fallback }
    $s = ($Raw.ToString()).Trim()
    if ([string]::IsNullOrWhiteSpace($s)) { return $Fallback }
    if ($s -eq '1' -or $s.Equals('true', [System.StringComparison]::OrdinalIgnoreCase)) { return $true }
    if ($s -eq '0' -or $s.Equals('false', [System.StringComparison]::OrdinalIgnoreCase)) { return $false }
    return $Fallback
}

function Compute-IdentityHex {
    param([string]$ModeFlag, [string]$SeriesFlag, [int]$PowerW, [int]$ModeVal)
    try {
        $mf = if ([string]::IsNullOrWhiteSpace($ModeFlag)) { '00' } else { $ModeFlag.Trim().PadLeft(2, '0').ToUpperInvariant() }
        if ($mf.Length -gt 2) { $mf = $mf.Substring(0, 2) }
        $sf = if ([string]::IsNullOrWhiteSpace($SeriesFlag)) { '00' } else { $SeriesFlag.Trim() }
        $sfInt = [Convert]::ToInt32($sf, 16)
        $valHex = [Convert]::ToString([Math]::Max(0, $ModeVal), 16).PadLeft(4, '0').ToUpperInvariant()
        if ($valHex.Length -gt 4) { $valHex = $valHex.Substring($valHex.Length - 4, 4) }

        if ((($sfInt -band 0x07) -ne 0) -or $PowerW -gt 2047) {
            $chosenExp = -1
            $chosenMant = 0
            $pow10 = 1
            for ($e = 0; $e -le 3; $e++) {
                if ($PowerW -eq 0) {
                    $chosenExp = 0; $chosenMant = 0; break
                }
                if (($PowerW % $pow10) -eq 0) {
                    $m = [int]($PowerW / $pow10)
                    if ($m -le 511) {
                        $chosenExp = $e
                        $chosenMant = $m
                        break
                    }
                }
                $pow10 *= 10
            }
            if ($chosenExp -lt 0) {
                $pow10 = 10
                for ($e = 1; $e -le 3; $e++) {
                    $m = [int][Math]::Round($PowerW / $pow10)
                    if ($m -le 511) {
                        $chosenExp = $e
                        $chosenMant = $m
                        break
                    }
                    $pow10 *= 10
                }
            }
            if ($chosenExp -ge 0) {
                $b1 = 0xF0 -bor (($chosenExp -band 0x03) -shl 1) -bor (($chosenMant -shr 8) -band 0x01)
                $b2 = $chosenMant -band 0xFF
                $sfHex = ($sfInt -band 0xFF).ToString('X2')
                return ($mf + $b1.ToString('X2') + $b2.ToString('X2') + $valHex + $sfHex).ToUpperInvariant()
            }
        }

        $powHex = [Convert]::ToString([Math]::Max(0, $PowerW), 16).PadLeft(3, '0').ToUpperInvariant()
        if ($powHex.Length -gt 3) { $powHex = $powHex.Substring($powHex.Length - 3, 3) }
        $b1 = $sfInt + [Convert]::ToInt32($powHex.Substring(0, 1), 16)
        return ($mf + $b1.ToString('X2') + $powHex.Substring(1, 2) + $valHex).ToUpperInvariant()
    } catch {
        return ''
    }
}

$models = New-Object System.Collections.Generic.List[object]
$usedModelIds = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
$intTempList = New-Object System.Collections.Generic.List[object]
$seenTemps = New-Object 'System.Collections.Generic.HashSet[int]'

$dbConfigs = @(
    @{
        Family = 'ConstantPower'
        RelPath = 'ProductName\Constant Power Drivers\CDCConfig.db'
        Sql = @"
SELECT
    m.LEDModel AS ModelName,
    m.LEDDriver AS SeriesName,
    m.MaxCurrent,
    m.DefaultCurrent,
    m.MaxVoltage,
    m.LEDModeValue AS ModelValRaw,
    d.LEDPower,
    d.LEDModeFlag AS ModeFlagRaw,
    d.LEDSeriesFlag,
    d.SmallPer,
    d.LargePer,
    d.DropPer,
    d.OffsetPer,
    d.CPUchip,
    d.IsDimEn AS DimEnRaw,
    d.PrgInterfaceEn,
    d.NfcInterfaceEn,
    d.OffLineEn,
    COALESCE(f.LEDSupportFun, '') AS SupportFun,
    COALESCE(f.LEDNOSupportFun, '') AS NoSupportFun,
    0 AS PrgDaliInterfaceEn,
    2048 AS NfcChipSpace,
    1024 AS StartNfcAdr
FROM LEDModel m
INNER JOIN LEDDriver d ON d.LEDDriver = m.LEDDriver
LEFT JOIN LEDFun f ON f.LEDNAME = m.LEDDriver
WHERE m.IsEnable = '1' AND d.IsEnable = '1'
ORDER BY m.LEDDriver, m.LEDModel
"@
        LoadTemp = $true
    },
    @{
        Family = 'DaliConstantPower'
        RelPath = 'ProductName\DALI Constant power drivers\CDCAxNzConfig.db'
        Sql = @"
SELECT
    m.LEDModel AS ModelName,
    m.LEDDriver AS SeriesName,
    m.MaxCurrent,
    m.DefaultCurrent,
    m.MaxVoltage,
    m.LEDModelValue AS ModelValRaw,
    d.LEDPower,
    d.LEDModelFlag AS ModeFlagRaw,
    d.LEDSeriesFlag,
    d.SmallPer,
    d.LargePer,
    d.DropPer,
    d.OffsetPer,
    d.CPUchip,
    d.TimeEn AS DimEnRaw,
    d.PrgInterfaceEn,
    d.NfcInterfaceEn,
    d.OffLineEn,
    COALESCE(f.LEDFunction, '') AS SupportFun,
    '' AS NoSupportFun,
    1 AS PrgDaliInterfaceEn,
    2048 AS NfcChipSpace,
    1024 AS StartNfcAdr
FROM LEDModel m
INNER JOIN LEDDriver d ON d.LEDDriver = m.LEDDriver
LEFT JOIN LEDFun f ON f.LEDDriver = m.LEDDriver
WHERE m.IsEnable = '1' AND d.IsEnable = '1'
ORDER BY m.LEDDriver, m.LEDModel
"@
        LoadTemp = $false
    },
    @{
        Family = 'IntelligentDriver'
        RelPath = 'ProductName\Intelligent Driver\NxMConfig.db'
        Sql = @"
SELECT
    m.SUFFIX_NAME AS ModelName,
    m.SERIESNAME AS SeriesName,
    m.MAXCURRENT AS MaxCurrent,
    m.DEFAULTCUR AS DefaultCurrent,
    m.MAXVOLTAGE AS MaxVoltage,
    m.CURRENT_VALUE AS ModelValRaw,
    d.DEVPOWER AS LEDPower,
    d.SUFFIX_IDENTIFY AS ModeFlagRaw,
    d.SERIESFLAG AS LEDSeriesFlag,
    m.SMALLPCT AS SmallPer,
    m.LARGEPCT AS LargePer,
    m.DROPPCT AS DropPer,
    m.OFFSETPCT AS OffsetPer,
    d.CPUCHIP AS CPUchip,
    1 AS DimEnRaw,
    COALESCE(il.PRGINTERFACE, 0) AS PrgInterfaceEn,
    COALESCE(il.PRGDALIINTERFACE, 0) AS PrgDaliInterfaceEn,
    COALESCE(il.NFCINTERFACE, 0) AS NfcInterfaceEn,
    COALESCE(d.ISOFFLINE, 0) AS OffLineEn,
    COALESCE(f.SUPPORTFUN, '') || ';' || COALESCE(df.SUPPORTFUN, '') AS SupportFun,
    COALESCE(f.NOSUPPORTFUN, '') || ';' || COALESCE(df.NOSUPPORTFUN, '') AS NoSupportFun,
    COALESCE(d.NFCCHIPSPACE, 2048) AS NfcChipSpace,
    COALESCE(d.StartNFCAdr, 1024) AS StartNfcAdr
FROM InventModel m
INNER JOIN InventDriver d ON d.SERIESNAME = m.SERIESNAME
LEFT JOIN INTERFACELINK il ON il.CFGINDEX = d.INTERFACECFG
LEFT JOIN LEDFun f ON f.SERIESNAME = m.SERIESNAME
LEFT JOIN DALILedFun df ON df.SERIESNAME = m.SERIESNAME
WHERE CAST(m.ENABLE AS TEXT) IN ('1', 'True', 'true')
  AND CAST(d.ENABLE AS TEXT) IN ('1', 'True', 'true')
ORDER BY m.SERIESNAME, m.SUFFIX_NAME
"@
        LoadTemp = $false
    }
)

foreach ($cfg in $dbConfigs) {
    $dbPath = Join-Path $TargetRoot $cfg.RelPath
    $conn = [Activator]::CreateInstance($connType, @("Data Source=$dbPath;Password=654321"))
    $conn.Open()
    try {
        if ($cfg.LoadTemp) {
            $tCmd = $conn.CreateCommand()
            $tCmd.CommandText = "SELECT TemValue, ADValue FROM INTTemInfo ORDER BY CAST(TemValue AS INTEGER)"
            $tr = $tCmd.ExecuteReader()
            while ($tr.Read()) {
                $tem = 0
                $ad = 0
                $tOk = [int]::TryParse($tr.GetValue(0).ToString().Trim(), [ref]$tem)
                $aOk = [int]::TryParse($tr.GetValue(1).ToString().Trim(), [ref]$ad)
                if ($tOk -and $aOk -and $seenTemps.Add($tem)) {
                    $intTempList.Add([PSCustomObject]@{
                        TemValue = $tem
                        AdValue = $ad
                    })
                }
            }
            $tr.Close()
        }

        $cmd = $conn.CreateCommand()
        $cmd.CommandText = $cfg.Sql
        $rd = $cmd.ExecuteReader()
        while ($rd.Read()) {
            $modelName = $rd['ModelName'].ToString().Trim()
            $seriesName = $rd['SeriesName'].ToString().Trim()
            if ([string]::IsNullOrWhiteSpace($modelName)) { continue }

            $modelId = $modelName
            if (-not $usedModelIds.Add($modelId)) {
                $suffix = if ($cfg.Family -eq 'DaliConstantPower') { ' [DALI]' } else { " [$($cfg.Family)]" }
                $modelId = "$modelName$suffix"
                if (-not $usedModelIds.Add($modelId)) { continue }
            }

            $maxCurA = Read-SafeDouble $rd['MaxCurrent'] 0.7
            $defCurA = Read-SafeDouble $rd['DefaultCurrent'] $maxCurA
            if ($defCurA -le 0) { $defCurA = $maxCurA }
            $maxVoltV = Read-SafeDouble $rd['MaxVoltage'] 100.0
            $powerW = [int][Math]::Round((Read-SafeDouble $rd['LEDPower'] 0.0))
            $modeValInt = [int][Math]::Round((Read-SafeDouble $rd['ModelValRaw'] 0.0))
            $modeFlag = $rd['ModeFlagRaw'].ToString().Trim()
            $seriesFlag = $rd['LEDSeriesFlag'].ToString().Trim()
            $idHex = Compute-IdentityHex -ModeFlag $modeFlag -SeriesFlag $seriesFlag -PowerW $powerW -ModeVal $modeValInt

            $smallPct = Read-SafeDouble $rd['SmallPer'] 10.0
            if ($smallPct -le 0 -or $smallPct -gt 100) { $smallPct = 10.0 }
            $largePct = Read-SafeDouble $rd['LargePer'] 70.0
            $dropPct = Read-SafeDouble $rd['DropPer'] 30.0
            $offsetPct = Read-SafeDouble $rd['OffsetPer'] 10.0

            $supRaw = $rd['SupportFun'].ToString()
            $supList = @($supRaw -split ';' | ForEach-Object { $_.Trim() } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
            $noSupRaw = $rd['NoSupportFun'].ToString()
            $noSupList = @($noSupRaw -split ';' | ForEach-Object { $_.Trim() } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })

            $nfcChipSpace = [int][Math]::Round((Read-SafeDouble $rd['NfcChipSpace'] 2048.0))
            if ($nfcChipSpace -le 0) { $nfcChipSpace = 2048 }
            $startNfcAdr = [int][Math]::Round((Read-SafeDouble $rd['StartNfcAdr'] 1024.0))
            if ($startNfcAdr -le 0) { $startNfcAdr = 1024 }

            $models.Add([PSCustomObject]@{
                ModelId = $modelId
                Family = $cfg.Family
                SeriesName = $seriesName
                ModelName = $modelName
                PowerW = $powerW
                MaxCurrentA = $maxCurA
                DefaultCurrentA = $defCurA
                MaxVoltageV = $maxVoltV
                SmallPer = $smallPct
                LargePer = $largePct
                DropPer = $dropPct
                OffsetPer = $offsetPct
                LedModeFlag = $modeFlag
                LedSeriesFlag = $seriesFlag
                LedModeValue = $modeValInt
                IdentityHex = $idHex
                CpuChip = $rd['CPUchip'].ToString().Trim()
                NfcChipSpace = $nfcChipSpace
                StartNfcAdr = $startNfcAdr
                IsDimEnabled = Read-SafeBool $rd['DimEnRaw'] $true
                PrgInterfaceEnabled = Read-SafeBool $rd['PrgInterfaceEn'] $true
                PrgDaliInterfaceEnabled = Read-SafeBool $rd['PrgDaliInterfaceEn'] ($cfg.Family -eq 'DaliConstantPower')
                NfcInterfaceEnabled = Read-SafeBool $rd['NfcInterfaceEn'] $false
                OfflineEnabled = Read-SafeBool $rd['OffLineEn'] $false
                SupportFeatures = $supList
                NoSupportFeatures = $noSupList
            })
        }
        $rd.Close()
    } finally {
        $conn.Close()
    }
}

$payload = [PSCustomObject]@{
    SchemaVersion = 1
    Families = @('ConstantPower', 'DaliConstantPower', 'IntelligentDriver')
    ModelCount = $models.Count
    Models = $models
    IntTempTable = $intTempList
}

$json = $payload | ConvertTo-Json -Depth 5 -Compress
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($OutJsonPath, $json, $utf8NoBom)
Write-Output "Exported $($models.Count) models and $($intTempList.Count) temperature points to '$OutJsonPath'."
'@

    $tempExportScript = Join-Path ([System.IO.Path]::GetTempPath()) ("blp-export-multiprog-cat-" + [Guid]::NewGuid().ToString('N') + '.ps1')
    try {
        [System.IO.File]::WriteAllText($tempExportScript, $exportScript, (New-Object System.Text.UTF8Encoding($false)))
        $global:LASTEXITCODE = 0
        & $sysWowPs -NoProfile -ExecutionPolicy Bypass -File $tempExportScript -TargetRoot $tempExtract -OutJsonPath $catalogExportPath
        if ($LASTEXITCODE -ne 0) {
            [Console]::Error.WriteLine("ERROR: Catalog JSON export failed (exit code $LASTEXITCODE).")
            exit $LASTEXITCODE
        }
    }
    finally {
        Remove-Item -LiteralPath $tempExportScript -Force -ErrorAction SilentlyContinue
    }

    # Copy ONLY the runtime Intelligent Driver NFC/Serial DLLs (catalog JSON already replaces all SQLite DBs)
    $srcIntelligentDir = Join-Path $tempExtract 'ProductName\Intelligent Driver'
    if (-not (Test-Path -LiteralPath $srcIntelligentDir -PathType Container)) {
        [Console]::Error.WriteLine("ERROR: Intelligent Driver directory missing in extracted payload: '$srcIntelligentDir'")
        exit 1
    }

    $dstIntelligentDir = Join-Path $resolvedTarget 'ProductName\Intelligent Driver'
    [void][System.IO.Directory]::CreateDirectory($dstIntelligentDir)

    $excludedIntelligentPatterns = @(
        'UserManual_*.pdf',
        'IntelligentProgrammer.exe',
        'IntelligentProgrammer.exe.config',
        'MUL_changeslog*.txt',
        'UpdateSet.xml',
        'NxMConfig.db'
    )

    foreach ($file in Get-ChildItem -LiteralPath $srcIntelligentDir -File) {
        $isExcluded = $false
        foreach ($pattern in $excludedIntelligentPatterns) {
            if ($file.Name -like $pattern) {
                $isExcluded = $true
                break
            }
        }
        if ($isExcluded) { continue }

        [System.IO.File]::Copy($file.FullName, (Join-Path $dstIntelligentDir $file.Name), $true)
    }

    Get-ChildItem -LiteralPath $resolvedTarget -Recurse -File -Include '*.dll', '*.exe' |
        Unblock-File -ErrorAction SilentlyContinue
}
finally {
    if (Test-Path -LiteralPath $tempExtract) {
        Remove-Item -LiteralPath $tempExtract -Recurse -Force -ErrorAction SilentlyContinue
    }
}

$requiredStagedFiles = @(
    'multiprog-catalog.json',
    'ProductName\Intelligent Driver\Communication.dll',
    'ProductName\Intelligent Driver\OBIDISC4NET.dll',
    'ProductName\Intelligent Driver\OBIDISC4NETnative.dll',
    'ProductName\Intelligent Driver\feisc.dll',
    'ProductName\Intelligent Driver\feusb.dll'
)

foreach ($relPath in $requiredStagedFiles) {
    $full = Join-Path $resolvedTarget $relPath
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
        [Console]::Error.WriteLine("ERROR: Verification failed; missing staged file '$full'.")
        exit 1
    }
}

$catalogInfo = Get-Item -LiteralPath $catalogExportPath
if ($catalogInfo.Length -lt 102400) {
    [Console]::Error.WriteLine("ERROR: Verification failed; '$catalogExportPath' is unexpectedly small ($($catalogInfo.Length) B).")
    exit 1
}

$stagedCount = (Get-ChildItem -LiteralPath $resolvedTarget -Recurse -File | Measure-Object).Count
Write-Output "Staged $stagedCount verified Multi Programmer files (catalog size: $($catalogInfo.Length) B) into '$resolvedTarget'."
