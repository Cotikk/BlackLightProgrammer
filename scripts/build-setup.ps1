[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$Version,
    [string]$FullZipPath,
    [string]$OutputDir
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))

$localDotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet'
if ((Test-Path -LiteralPath $localDotnet -PathType Container) -and
    ($env:PATH -notlike "*$localDotnet*")) {
    $env:PATH = "$localDotnet;$env:PATH"
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    $propsPath = Join-Path $repoRoot 'Directory.Build.props'
    if (Test-Path -LiteralPath $propsPath -PathType Leaf) {
        [xml]$propsXml = Get-Content -LiteralPath $propsPath
        $Version = $propsXml.Project.PropertyGroup.Version
    }
    else {
        $Version = '0.1.0'
    }
}

$cleanVersion = $Version.Trim().TrimStart('v', 'V')
$asmVer = ($cleanVersion -split '-')[0] + '.0'

$resolvedOutDir = if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    Join-Path $repoRoot (Join-Path 'dist\releases' "v$cleanVersion")
}
else {
    [System.IO.Path]::GetFullPath($OutputDir)
}

if (-not (Test-Path -LiteralPath $resolvedOutDir -PathType Container)) {
    [void][System.IO.Directory]::CreateDirectory($resolvedOutDir)
}

$setupProject = Join-Path $repoRoot 'src\BlackLightProgrammer.Setup\BlackLightProgrammer.Setup.csproj'
Write-Output "Building BlackLightProgrammer.Setup ($Configuration, v$cleanVersion, net48)..."
dotnet build $setupProject -c $Configuration `
    -p:Version=$cleanVersion `
    -p:AssemblyVersion=$asmVer `
    -p:FileVersion=$asmVer `
    -p:InformationalVersion=$cleanVersion `
    -p:DebugType=None `
    -p:DebugSymbols=false

if ($LASTEXITCODE -ne 0) {
    [Console]::Error.WriteLine("ERROR: dotnet build failed for BlackLightProgrammer.Setup (exit code $LASTEXITCODE).")
    exit $LASTEXITCODE
}

$stubExePath = Join-Path $repoRoot "src\BlackLightProgrammer.Setup\bin\$Configuration\net48\BlackLightProgrammer.Setup.exe"
if (-not (Test-Path -LiteralPath $stubExePath -PathType Leaf)) {
    [Console]::Error.WriteLine("ERROR: Compiled Setup stub not found at '$stubExePath'.")
    exit 1
}

$stubInfo = Get-Item -LiteralPath $stubExePath
if ($stubInfo.Length -gt 2MB) {
    [Console]::Error.WriteLine("ERROR: Setup stub is unexpectedly large ($($stubInfo.Length) B).")
    exit 1
}

$webSetupPath = Join-Path $resolvedOutDir "BlackLightProgrammer-v${cleanVersion}-WebSetup.exe"
[System.IO.File]::Copy($stubExePath, $webSetupPath, $true)
Write-Output ("Created Online Web-Setup: '{0}' ({1:N1} KB)" -f $webSetupPath, ($stubInfo.Length / 1KB))

if (-not [string]::IsNullOrWhiteSpace($FullZipPath)) {
    $resolvedZip = [System.IO.Path]::GetFullPath($FullZipPath)
    if (-not (Test-Path -LiteralPath $resolvedZip -PathType Leaf)) {
        [Console]::Error.WriteLine("ERROR: FullZipPath not found: '$resolvedZip'")
        exit 1
    }

    $offlineSetupPath = Join-Path $resolvedOutDir "BlackLightProgrammer-v${cleanVersion}-Setup.exe"
    $zipInfo = Get-Item -LiteralPath $resolvedZip

    Write-Output "Packaging Offline SFX Setup '$offlineSetupPath'..."
    $outFs = [System.IO.File]::Open($offlineSetupPath, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
    try {
        $stubFs = [System.IO.File]::OpenRead($stubExePath)
        try {
            $stubFs.CopyTo($outFs, 81920)
        }
        finally {
            $stubFs.Dispose()
        }

        $zipFs = [System.IO.File]::OpenRead($resolvedZip)
        try {
            $zipFs.CopyTo($outFs, 81920)
        }
        finally {
            $zipFs.Dispose()
        }

        $magic = [System.Text.Encoding]::ASCII.GetBytes('BLPSFX01')
        $offsetBytes = [System.BitConverter]::GetBytes([int64]$stubInfo.Length)
        $lengthBytes = [System.BitConverter]::GetBytes([int64]$zipInfo.Length)

        $outFs.Write($magic, 0, $magic.Length)
        $outFs.Write($offsetBytes, 0, $offsetBytes.Length)
        $outFs.Write($lengthBytes, 0, $lengthBytes.Length)
    }
    finally {
        $outFs.Dispose()
    }

    # Verify written trailer
    $sfxInfo = Get-Item -LiteralPath $offlineSetupPath
    $expectedLen = $stubInfo.Length + $zipInfo.Length + 24
    if ($sfxInfo.Length -ne $expectedLen) {
        [Console]::Error.WriteLine("ERROR: Offline SFX length mismatch (expected $expectedLen, got $($sfxInfo.Length)).")
        exit 1
    }

    Write-Output ("Created Offline SFX Setup: '{0}' ({1:N1} MB)" -f $offlineSetupPath, ($sfxInfo.Length / 1MB))
}
