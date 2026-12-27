[CmdletBinding()]
param(
    [string]$Version = '0.4.0',
    [string]$Executable = (Join-Path $PSScriptRoot 'dist\Arkadia Downloader.exe'),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'dist\installer')
)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'The installer build requires Windows.' }
if ($Version -notmatch '^\d{1,3}\.\d{1,3}\.\d{1,5}$') { throw 'Invalid MSI version.' }
$Executable = (Get-Item -LiteralPath $Executable).FullName
$wixBin = if ($env:WIX) { Join-Path $env:WIX 'bin' } else { Join-Path ${env:ProgramFiles(x86)} 'WiX Toolset v3.14\bin' }
$candle = Join-Path $wixBin 'candle.exe'
$light = Join-Path $wixBin 'light.exe'
if (!(Test-Path -LiteralPath $candle) -or !(Test-Path -LiteralPath $light)) {
    $candle = (Get-Command candle.exe -ErrorAction Stop).Source
    $light = (Get-Command light.exe -ErrorAction Stop).Source
}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$obj = Join-Path $OutputDirectory 'Arkadia.wixobj'
$msi = Join-Path $OutputDirectory 'Arkadia-Downloader-Setup-x64.msi'
& $candle -nologo -arch x64 "-dAppVersion=$Version" "-dAppExe=$Executable" -out $obj (Join-Path $PSScriptRoot 'installer\Arkadia.wxs')
if ($LASTEXITCODE -ne 0) { throw "WiX candle failed: $LASTEXITCODE" }
& $light -nologo -out $msi $obj
if ($LASTEXITCODE -ne 0) { throw "WiX light failed: $LASTEXITCODE" }
Write-Host "Built installer: $msi"
