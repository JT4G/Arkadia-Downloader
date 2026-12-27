[CmdletBinding()]
param(
    [string]$Version = '0.4.1',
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
# Create the standard MSI wizard's branded bitmaps locally from the embedded
# app artwork. No external graphics downloads or additional runtime dependencies.
Add-Type -AssemblyName System.Drawing
$png = Join-Path $PSScriptRoot 'assets\Arkadia.png'
$ico = Join-Path $PSScriptRoot 'assets\Arkadia.ico'
$bannerPath = Join-Path $OutputDirectory 'Banner.bmp'
$dialogPath = Join-Path $OutputDirectory 'Dialog.bmp'
$brand = [Drawing.Image]::FromFile($png)
try {
    $banner = New-Object Drawing.Bitmap 493,58
    $g = [Drawing.Graphics]::FromImage($banner)
    try {
        $g.Clear([Drawing.Color]::White)
        $g.FillRectangle([Drawing.Brushes]::WhiteSmoke,0,55,493,3)
        $g.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.DrawImage($brand,438,5,48,48)
        $banner.Save($bannerPath,[Drawing.Imaging.ImageFormat]::Bmp)
    } finally { $g.Dispose(); $banner.Dispose() }
    $dialog = New-Object Drawing.Bitmap 493,312
    $g = [Drawing.Graphics]::FromImage($dialog)
    $panel = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(14,32,39))
    try {
        $g.Clear([Drawing.Color]::White)
        $g.FillRectangle($panel,0,0,164,312)
        $g.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.DrawImage($brand,21,94,122,122)
        $dialog.Save($dialogPath,[Drawing.Imaging.ImageFormat]::Bmp)
    } finally { $g.Dispose(); $dialog.Dispose(); $panel.Dispose() }
} finally { $brand.Dispose() }

$obj = Join-Path $OutputDirectory 'Arkadia.wixobj'
$uiObj = Join-Path $OutputDirectory 'SetupUI.wixobj'
$msi = Join-Path $OutputDirectory 'Arkadia-Downloader-Setup-x64.msi'
& $candle -nologo -arch x64 "-dAppVersion=$Version" "-dAppExe=$Executable" "-dAppIcon=$ico" "-dBannerBmp=$bannerPath" "-dDialogBmp=$dialogPath" -out $obj (Join-Path $PSScriptRoot 'installer\Arkadia.wxs')
if ($LASTEXITCODE -ne 0) { throw "WiX candle failed: $LASTEXITCODE" }
& $candle -nologo -arch x64 -out $uiObj (Join-Path $PSScriptRoot 'installer\SetupUI.wxs')
if ($LASTEXITCODE -ne 0) { throw "WiX setup UI compilation failed: $LASTEXITCODE" }
& $light -nologo -ext WixUIExtension -ext WixUtilExtension -cultures:en-us -out $msi $obj $uiObj
if ($LASTEXITCODE -ne 0) { throw "WiX light failed: $LASTEXITCODE" }
Write-Host "Built branded guided installer: $msi"
