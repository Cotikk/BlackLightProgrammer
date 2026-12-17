[CmdletBinding()]
param(
    [string]$Version,
    [string]$Configuration = 'Release',
    [switch]$PublishGitHubRelease
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))

if ([string]::IsNullOrWhiteSpace($Version)) {
    $propsPath = Join-Path $repoRoot 'Directory.Build.props'
    if (-not (Test-Path -LiteralPath $propsPath -PathType Leaf)) {
        [Console]::Error.WriteLine("ERROR: Directory.Build.props not found and -Version was not specified.")
        exit 1
    }

    [xml]$propsXml = Get-Content -LiteralPath $propsPath
    $Version = $propsXml.Project.PropertyGroup.Version
}

$cleanVersion = $Version.Trim().TrimStart('v', 'V')
if ([string]::IsNullOrWhiteSpace($cleanVersion)) {
    [Console]::Error.WriteLine("ERROR: Resolved release version is empty.")
    exit 1
}

$tagName = "v$cleanVersion"
$changelogPath = Join-Path $repoRoot 'CHANGELOG.md'
if (-not (Test-Path -LiteralPath $changelogPath -PathType Leaf)) {
    [Console]::Error.WriteLine("ERROR: CHANGELOG.md not found at '$changelogPath'.")
    exit 1
}

$changelogLines = Get-Content -LiteralPath $changelogPath -Encoding UTF8
$headerRegex = '^##\s+\[(?:v)?' + [regex]::Escape($cleanVersion) + '\]'
$capturing = $false
$noteLines = New-Object System.Collections.Generic.List[string]

foreach ($line in $changelogLines) {
    if ($line -match $headerRegex) {
        $capturing = $true
        continue
    }

    if ($capturing -and $line -match '^##\s+\[') {
        break
    }

    if ($capturing) {
        $noteLines.Add($line)
    }
}

$releaseNotes = ($noteLines -join "`n").Trim()
if (-not $capturing -or [string]::IsNullOrWhiteSpace($releaseNotes)) {
    [Console]::Error.WriteLine("ERROR: Release notes for '## [$tagName]' were not found or are empty in CHANGELOG.md.")
    exit 1
}

$publishScript = Join-Path $PSScriptRoot 'publish-standalone.ps1'
Write-Output "Building standalone distribution for $tagName..."
$global:LASTEXITCODE = 0
& $publishScript -Configuration $Configuration -Version $cleanVersion
if ($LASTEXITCODE -ne 0) {
    [Console]::Error.WriteLine("ERROR: publish-standalone.ps1 failed with exit code $LASTEXITCODE.")
    exit $LASTEXITCODE
}

$distDir = Join-Path $repoRoot 'dist\BlackLightProgrammer'
$manifestPath = Join-Path $distDir 'update-manifest.json'
if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    [Console]::Error.WriteLine("ERROR: update-manifest.json missing at '$manifestPath'.")
    exit 1
}

$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json

$releaseOutDir = Join-Path $repoRoot (Join-Path 'dist\releases' $tagName)
if (Test-Path -LiteralPath $releaseOutDir) {
    Remove-Item -LiteralPath $releaseOutDir -Recurse -Force
}
[void][System.IO.Directory]::CreateDirectory($releaseOutDir)

$notesOutPath = Join-Path $releaseOutDir 'release-notes.md'
$manifestOutPath = Join-Path $releaseOutDir 'update-manifest.json'
$appZipPath = Join-Path $releaseOutDir $manifest.appUpdateAssetName
$fullZipPath = Join-Path $releaseOutDir $manifest.fullAssetName

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($notesOutPath, $releaseNotes + "`n", $utf8NoBom)
[System.IO.File]::Copy($manifestPath, $manifestOutPath, $true)

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

Write-Output "Packaging delta update asset '$($manifest.appUpdateAssetName)'..."
$appZip = [System.IO.Compression.ZipFile]::Open($appZipPath, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($prop in $manifest.appFiles.PSObject.Properties) {
        $relForward = $prop.Name
        $relNative = $relForward.Replace('/', [System.IO.Path]::DirectorySeparatorChar)
        $srcFile = Join-Path $distDir $relNative
        if (-not (Test-Path -LiteralPath $srcFile -PathType Leaf)) {
            throw "App file listed in update-manifest.json was not found: '$srcFile'"
        }
        [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $appZip,
            $srcFile,
            $relForward,
            [System.IO.Compression.CompressionLevel]::Optimal)
    }

    [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
        $appZip,
        $manifestPath,
        'update-manifest.json',
        [System.IO.Compression.CompressionLevel]::Optimal)
}
finally {
    $appZip.Dispose()
}

Write-Output "Packaging full distribution asset '$($manifest.fullAssetName)'..."
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $distDir,
    $fullZipPath,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $false)

$buildSetupScript = Join-Path $PSScriptRoot 'build-setup.ps1'
if (-not (Test-Path -LiteralPath $buildSetupScript -PathType Leaf)) {
    [Console]::Error.WriteLine("ERROR: build-setup.ps1 not found at '$buildSetupScript'.")
    exit 1
}

$global:LASTEXITCODE = 0
& $buildSetupScript -Configuration $Configuration -Version $cleanVersion -FullZipPath $fullZipPath -OutputDir $releaseOutDir
if ($LASTEXITCODE -ne 0) {
    [Console]::Error.WriteLine("ERROR: build-setup.ps1 failed with exit code $LASTEXITCODE.")
    exit $LASTEXITCODE
}

$offlineSetupPath = Join-Path $releaseOutDir "BlackLightProgrammer-v${cleanVersion}-Setup.exe"
$webSetupPath = Join-Path $releaseOutDir "BlackLightProgrammer-v${cleanVersion}-WebSetup.exe"

Write-Output ''
Write-Output "Release artifacts ready in '$releaseOutDir':"
foreach ($artifact in @($notesOutPath, $manifestOutPath, $appZipPath, $fullZipPath, $offlineSetupPath, $webSetupPath)) {
    $info = Get-Item -LiteralPath $artifact
    $sizeStr = if ($info.Length -ge 1MB) { "{0:N1} MB" -f ($info.Length / 1MB) } else { "{0:N1} KB" -f ($info.Length / 1KB) }
    Write-Output ("  - {0,-45} {1,10}" -f $info.Name, $sizeStr)
}

if (-not $PublishGitHubRelease) {
    exit 0
}

$assetPaths = @($manifestOutPath, $appZipPath, $fullZipPath, $offlineSetupPath, $webSetupPath)
$ghCmd = Get-Command gh -ErrorAction SilentlyContinue | Select-Object -First 1

if ($null -ne $ghCmd) {
    Write-Output "Publishing GitHub Release $tagName via gh CLI..."
    $global:LASTEXITCODE = 0
    & $ghCmd.Source release create $tagName @assetPaths --title "BlackLightProgrammer $tagName" --notes-file $notesOutPath
    if ($LASTEXITCODE -ne 0) {
        [Console]::Error.WriteLine("ERROR: gh release create failed with exit code $LASTEXITCODE.")
        exit $LASTEXITCODE
    }
    Write-Output "GitHub Release $tagName published via gh CLI."
    exit 0
}

if (-not [string]::IsNullOrWhiteSpace($env:GITHUB_TOKEN)) {
    Write-Output "Publishing GitHub Release $tagName via GitHub REST API..."
    $headers = @{
        Authorization = "Bearer $($env:GITHUB_TOKEN)"
        Accept        = 'application/vnd.github+json'
        'User-Agent'  = "BlackLightProgrammer-Release/$cleanVersion"
    }

    $bodyJson = @{
        tag_name   = $tagName
        name       = "BlackLightProgrammer $tagName"
        body       = $releaseNotes
        draft      = $false
        prerelease = ($cleanVersion -match '-')
    } | ConvertTo-Json -Depth 4

    $releaseResp = Invoke-RestMethod `
        -Method Post `
        -Uri 'https://api.github.com/repos/Cotikk/BlackLightProgrammer/releases' `
        -Headers $headers `
        -ContentType 'application/json; charset=utf-8' `
        -Body ([System.Text.Encoding]::UTF8.GetBytes($bodyJson))

    $uploadBase = ($releaseResp.upload_url -replace '\{\?name,label\}$', '')
    foreach ($assetPath in $assetPaths) {
        $assetName = [System.IO.Path]::GetFileName($assetPath)
        $uploadUri = "${uploadBase}?name=$([uri]::EscapeDataString($assetName))"
        $contentType = if ($assetName.EndsWith('.zip')) { 'application/zip' } else { 'application/json' }
        Write-Output "  Uploading $assetName..."
        [void](Invoke-RestMethod `
            -Method Post `
            -Uri $uploadUri `
            -Headers $headers `
            -ContentType $contentType `
            -InFile $assetPath)
    }

    Write-Output "GitHub Release $tagName published: $($releaseResp.html_url)"
    exit 0
}

[Console]::Error.WriteLine("ERROR: Cannot publish GitHub Release automatically: neither 'gh' CLI nor `$env:GITHUB_TOKEN is available.")
[Console]::Error.WriteLine("You can publish manually at https://github.com/Cotikk/BlackLightProgrammer/releases/new?tag=$tagName by attaching:")
foreach ($a in $assetPaths) { [Console]::Error.WriteLine("  $a") }
exit 1
