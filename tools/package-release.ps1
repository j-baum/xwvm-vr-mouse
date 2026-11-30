param(
    [string]$Version = "0.5.2"
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$distDir = Join-Path $repoRoot "dist"
$stageDir = Join-Path ([System.IO.Path]::GetTempPath()) "XWVM-VR-Mouse-$Version"
$archivePath = Join-Path $distDir "XWVM-VR-Mouse-$Version.zip"

if (Test-Path $stageDir) {
    Remove-Item $stageDir -Recurse -Force
}

New-Item $stageDir -ItemType Directory | Out-Null
New-Item $distDir -ItemType Directory -Force | Out-Null
Copy-Item (Join-Path $repoRoot "plugin") $stageDir -Recurse
Copy-Item (Join-Path $repoRoot "README.md") $stageDir
Copy-Item (Join-Path $repoRoot "THIRD_PARTY_NOTICES.md") $stageDir
Copy-Item (Join-Path $repoRoot "licenses") $stageDir -Recurse

if (Test-Path $archivePath) {
    Remove-Item $archivePath -Force
}

Compress-Archive -Path $stageDir -DestinationPath $archivePath
Remove-Item $stageDir -Recurse -Force
Write-Host "Created $archivePath"
