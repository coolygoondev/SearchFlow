param(
    [string]$Version = "1.1.0",
    [string]$Repo = "coolygoondev/SearchFlow"
)

$ErrorActionPreference = "Stop"
$url = "https://github.com/$Repo/releases/download/v$Version/SearchFlow-win-x64-portable.zip"
$tmp = Join-Path $env:TEMP "SearchFlow-win-x64-portable-$Version.zip"

Write-Host "Downloading $url ..."
Invoke-WebRequest -Uri $url -OutFile $tmp -UseBasicParsing
$hash = (Get-FileHash -Path $tmp -Algorithm SHA256).Hash
Remove-Item $tmp -Force -ErrorAction SilentlyContinue

$installerPath = Join-Path $PSScriptRoot "coolygoondev.SearchFlow.installer.yaml"
$content = Get-Content $installerPath -Raw
$content = $content -replace "InstallerSha256: .*", "InstallerSha256: $hash"
$content = $content -replace "PackageVersion: .*", "PackageVersion: $Version"
$content = $content -replace "/download/v[^/]+/", "/download/v$Version/"
Set-Content -Path $installerPath -Value $content -Encoding UTF8 -NoNewline

Write-Host "Updated $installerPath with SHA256: $hash"
