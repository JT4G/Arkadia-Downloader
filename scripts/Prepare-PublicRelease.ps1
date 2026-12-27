$ErrorActionPreference = 'Stop'
$Root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $Root 'dist\Arkadia Downloader.exe'
$version = (Get-Item -LiteralPath $exe).VersionInfo.FileVersion
if ($version -ne '0.4.3.0') { throw "Unexpected release executable version: $version" }
$portable = Join-Path $Root 'dist\Arkadia-Downloader.exe'
Copy-Item -LiteralPath $exe -Destination $portable
& (Join-Path $Root 'Build-Installer.ps1') -Version '0.4.3' -Executable $portable
$msi = Join-Path $Root 'dist\installer\Arkadia-Downloader-Setup-x64.msi'
& (Join-Path $PSScriptRoot 'Test-InstallerUI.ps1') -Msi $msi
$verifiedExe = Join-Path $Root 'dist\verified-exe'
$verifiedMsi = Join-Path $Root 'dist\verified-msi'
& (Join-Path $PSScriptRoot 'Test-ReleaseSecurity.ps1') -Executable $portable -OutputDirectory $verifiedExe
& (Join-Path $PSScriptRoot 'Test-ReleaseSecurity.ps1') -Executable $msi -OutputDirectory $verifiedMsi
$release = Join-Path $Root 'dist\release'
New-Item -ItemType Directory -Path $release -ErrorAction Stop | Out-Null
Copy-Item (Join-Path $verifiedExe 'Arkadia-Downloader.exe') $release
Copy-Item (Join-Path $verifiedMsi 'Arkadia-Downloader-Setup-x64.msi') $release
Copy-Item (Join-Path $verifiedExe 'SECURITY-REPORT.json') (Join-Path $release 'SECURITY-REPORT-EXE.json')
Copy-Item (Join-Path $verifiedMsi 'SECURITY-REPORT.json') (Join-Path $release 'SECURITY-REPORT-MSI.json')
$checksums = @(Get-Content -LiteralPath (Join-Path $verifiedExe 'SHA256SUMS.txt')) +
             @(Get-Content -LiteralPath (Join-Path $verifiedMsi 'SHA256SUMS.txt'))
$checksums | Set-Content -LiteralPath (Join-Path $release 'SHA256SUMS.txt') -Encoding ASCII
& (Join-Path $PSScriptRoot 'Test-Installer.ps1') -Msi (Join-Path $release 'Arkadia-Downloader-Setup-x64.msi') -Executable (Join-Path $release 'Arkadia-Downloader.exe')
# The verified artifacts must still match the exact scanned bytes after testing.
foreach ($line in $checksums) {
    if ($line -notmatch '^([0-9a-f]{64})  (Arkadia-Downloader.exe|Arkadia-Downloader-Setup-x64.msi)$') { throw 'Malformed release checksum.' }
    $expected = $Matches[1]; $name = $Matches[2]
    if ((Get-FileHash -LiteralPath (Join-Path $release $name) -Algorithm SHA256).Hash.ToLowerInvariant() -cne $expected) {
        throw "Release file changed after scanning: $name"
    }
}
