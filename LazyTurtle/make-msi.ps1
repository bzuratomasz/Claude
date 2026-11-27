<#
.SYNOPSIS
    Builds the Lazy Turtle MSI package. Asks for the version number.

.DESCRIPTION
    1. Asks for the version (or takes it from -Version) and checks it is a valid MSI ProductVersion.
    2. Builds src\LazyTurtle (WinForms, .NET Framework 4.0) in Release with that version.
    3. Installs/restores the WiX 5 command line tool as a local dotnet tool (.config\dotnet-tools.json).
    4. Builds installer\Package.wxs into out\LazyTurtle-<version>.msi (x86, Windows 7 SP1 .. Windows 11).

    MSI upgrades only compare the first three parts (major.minor.build), so each release must raise
    one of them, otherwise the new MSI will not replace the installed one.

    Requirements: .NET SDK 8+ and the .NET Framework 4.0 targeting pack (installed with Visual Studio).
    Internet access to nuget.org is needed once to fetch WiX.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\make-msi.ps1
    powershell -ExecutionPolicy Bypass -File .\make-msi.ps1 -Version 4.1.0
#>
param(
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$root       = $PSScriptRoot
$project    = Join-Path $root 'src\LazyTurtle\LazyTurtle.csproj'
$binDir     = Join-Path $root 'src\LazyTurtle\bin\Release\net40'
$outDir     = Join-Path $root 'out'
$wxs        = Join-Path $root 'installer\Package.wxs'
$iconFile   = Join-Path $root 'src\LazyTurtle\Assets\app.ico'
$license    = Join-Path $root 'installer\License.rtf'
$wixVersion = '5.0.2'

function Test-MsiVersion([string]$v) {
    # MSI ProductVersion: major.minor.build  (major,minor <= 255, build <= 65535)
    if ($v -notmatch '^(\d+)\.(\d+)\.(\d+)$') { return $false }
    return ([int]$Matches[1] -le 255 -and [int]$Matches[2] -le 255 -and [int]$Matches[3] -le 65535)
}

function Get-LastVersion {
    # Newest version from out\LazyTurtle-x.y.z.msi, otherwise the <Version> in the csproj.
    $built = Get-ChildItem $outDir -Filter 'LazyTurtle-*.msi' -ErrorAction SilentlyContinue |
        ForEach-Object { if ($_.BaseName -match '^LazyTurtle-(\d+\.\d+\.\d+)$') { [version]$Matches[1] } } |
        Sort-Object -Descending | Select-Object -First 1
    if ($built) { return $built.ToString() }
    $xml = [xml](Get-Content $project -Raw)
    $v = ($xml.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
    if ($v) { return $v } else { return $null }
}

# ---- Version -------------------------------------------------------------------------------------
$last = Get-LastVersion
while (-not (Test-MsiVersion $Version)) {
    if ($Version) { Write-Host "  '$Version' is not a valid version. Use major.minor.build, e.g. 4.1.0 (max 255.255.65535)." -ForegroundColor Yellow }
    $hint = if ($last) { " (last: $last)" } else { '' }
    $Version = (Read-Host "Version number$hint").Trim()
}

if ($last -and ([version]$Version -le [version]$last)) {
    Write-Host "  Warning: $Version is not higher than $last - it will not upgrade an installed $last." -ForegroundColor Yellow
    $answer = Read-Host 'Continue anyway? [y/N]'
    if ($answer -notmatch '^(y|yes|t|tak)$') { Write-Host 'Cancelled.'; exit 1 }
}

$msi = Join-Path $outDir "LazyTurtle-$Version.msi"
if (Test-Path $msi) {
    $answer = Read-Host "$msi already exists. Overwrite? [y/N]"
    if ($answer -notmatch '^(y|yes|t|tak)$') { Write-Host 'Cancelled.'; exit 1 }
}

Push-Location $root
try {
    # ---- Build the game ------------------------------------------------------------------------------
    Write-Host "==> Building Lazy Turtle $Version (Release)" -ForegroundColor Cyan
    dotnet build $project -c Release -nologo "-p:Version=$Version"
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }

    # ---- WiX toolset (local dotnet tool) ------------------------------------------------------------
    Write-Host "==> Preparing WiX $wixVersion" -ForegroundColor Cyan
    $manifest = Join-Path $root '.config\dotnet-tools.json'
    if (-not (Test-Path $manifest)) {
        dotnet new tool-manifest | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "dotnet new tool-manifest failed ($LASTEXITCODE)" }
    }
    if (-not (Select-String -Path $manifest -Pattern '"wix"' -Quiet)) {
        dotnet tool install wix --version $wixVersion
        if ($LASTEXITCODE -ne 0) { throw "dotnet tool install wix failed ($LASTEXITCODE)" }
    }
    dotnet tool restore
    if ($LASTEXITCODE -ne 0) { throw "dotnet tool restore failed ($LASTEXITCODE)" }
    dotnet wix extension add "WixToolset.UI.wixext/$wixVersion"
    if ($LASTEXITCODE -ne 0) { throw "wix extension add failed ($LASTEXITCODE)" }

    # ---- License text shown by the installer UI ------------------------------------------------------
    if (-not (Test-Path $license)) {
        Write-Host "  installer\License.rtf not found - creating a default one (edit it to change the text)." -ForegroundColor Yellow
        $rtf = @(
            '{\rtf1\ansi\deff0{\fonttbl{\f0 Segoe UI;}}\f0\fs20',
            '{\b Lazy Turtle}\par\par',
            'A free school quiz adventure for kids aged 6-9.\par\par',
            'This software is provided "as is", without warranty of any kind. ',
            'You may install and use it freely at home and at school.\par',
            '}'
        ) -join "`r`n"
        [System.IO.File]::WriteAllText($license, $rtf, [System.Text.Encoding]::ASCII)
    }

    # ---- MSI ------------------------------------------------------------------------------------------
    Write-Host '==> Building MSI' -ForegroundColor Cyan
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
    dotnet wix build $wxs `
        -arch x86 `
        -ext WixToolset.UI.wixext `
        -d "Version=$Version" `
        -d "BinDir=$binDir" `
        -d "IconFile=$iconFile" `
        -d "LicenseFile=$license" `
        -o $msi
    if ($LASTEXITCODE -ne 0) { throw "wix build failed ($LASTEXITCODE)" }
    Remove-Item (Join-Path $outDir '*.wixpdb') -ErrorAction SilentlyContinue

    $size = [math]::Round((Get-Item $msi).Length / 1KB)
    Write-Host "==> Done: $msi ($size KB)" -ForegroundColor Green
}
finally {
    Pop-Location
}
