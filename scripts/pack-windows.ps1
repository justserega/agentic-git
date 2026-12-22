param(
    [string]$Version = "",
    [string]$Rid = "win-x64",
    [string]$OutputDir = "dist\releases",
    [switch]$SkipPublish
)

$ErrorActionPreference = "Stop"

$RootDir = Split-Path -Parent $PSScriptRoot
$CsprojPath = Join-Path $RootDir "src\Agit\Agit.csproj"
$IconPath = Join-Path $RootDir "src\Agit\Assets\Agit.ico"

if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$csproj = Get-Content -Path $CsprojPath
    $Version = ($csproj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
    if ([string]::IsNullOrWhiteSpace($Version)) {
        $Version = "0.1.0"
    }
}

$vpk = Get-Command vpk -ErrorAction SilentlyContinue
if (-not $vpk) {
    Write-Error "Velopack CLI (vpk) is not installed. Install it with: dotnet tool install -g vpk"
    exit 1
}

$PublishDir = Join-Path $RootDir "dist\publish\$Rid"
$ResolvedOutputDir = if ([System.IO.Path]::IsPathRooted($OutputDir)) { $OutputDir } else { Join-Path $RootDir $OutputDir }

if (-not $SkipPublish) {
    if (Test-Path $PublishDir) {
        Remove-Item -Recurse -Force $PublishDir
    }

    Write-Host "Publishing Agit v$Version ($Rid)..."
    dotnet publish $CsprojPath `
        -c Release `
        -r $Rid `
        --self-contained true `
        -p:Version=$Version `
        -o $PublishDir

    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}

New-Item -ItemType Directory -Force -Path $ResolvedOutputDir | Out-Null

Write-Host "Packing Velopack installer v$Version ($Rid) -> $ResolvedOutputDir..."
vpk pack `
    --packId Agit `
    --packVersion $Version `
    --packDir $PublishDir `
    --mainExe Agit.exe `
    --runtime $Rid `
    --channel $Rid `
    --packTitle Agit `
    --icon $IconPath `
    --outputDir $ResolvedOutputDir

if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

Write-Host "Done! Velopack release artifacts written to: $ResolvedOutputDir"
