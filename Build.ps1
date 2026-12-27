[CmdletBinding()]
param([switch]$Test, [switch]$Launch, [switch]$TestDenoInstall, [switch]$TestFFmpegInstall, [switch]$TestAppUpdate)

$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Build.ps1 requires Windows with .NET Framework 4.8.' }

$Root = $PSScriptRoot
$Framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$Compiler = Join-Path $Framework 'csc.exe'
if (-not (Test-Path -LiteralPath $Compiler)) { throw 'The built-in 64-bit .NET Framework C# compiler is missing.' }

function Find-FrameworkAssembly([string] $Name) {
    foreach ($Directory in @($Framework, (Join-Path $Framework 'WPF'))) {
        $Path = Join-Path $Directory $Name
        if (Test-Path -LiteralPath $Path) { return $Path }
    }
    throw "Missing .NET Framework assembly: $Name"
}

function Invoke-Compiler([string[]] $CompilerArguments) {
    & $Compiler @CompilerArguments
    if ($LASTEXITCODE -ne 0) { throw "C# compiler returned exit code $LASTEXITCODE." }
}

$Dist = Join-Path $Root 'dist'
New-Item -ItemType Directory -Path $Dist -Force | Out-Null
$Exe = Join-Path $Dist 'Arkadia Downloader.exe'
$References = @('System.dll', 'System.Core.dll', 'System.Web.Extensions.dll', 'System.IO.Compression.dll', 'System.IO.Compression.FileSystem.dll', 'System.Xaml.dll', 'System.Windows.Forms.dll', 'WindowsBase.dll', 'PresentationCore.dll', 'PresentationFramework.dll') |
    ForEach-Object { '/reference:' + (Find-FrameworkAssembly $_) }
$Common = @('/nologo', '/platform:x64', '/optimize+', '/codepage:65001', '/warn:4')
$AppArgs = $Common + @('/target:winexe', "/out:$Exe",
    ("/win32icon:" + (Join-Path $Root 'assets\Arkadia.ico')),
    ("/resource:" + (Join-Path $Root 'assets\Arkadia.png') + ',Arkadia.Brand.png'),
    ("/win32manifest:" + (Join-Path $Root 'src\app.manifest')),
    ("/resource:" + (Join-Path $Root 'src\MainWindow.xaml') + ',Arkadia.MainWindow.xaml')) +
    @($References) + @((Join-Path $Root 'src\Core.cs'), (Join-Path $Root 'src\Threads.cs'), (Join-Path $Root 'src\Updates.cs'), (Join-Path $Root 'src\Program.cs'))
Invoke-Compiler $AppArgs

Write-Host "Built: $Exe" -ForegroundColor Green

if ($Test -or $TestDenoInstall -or $TestFFmpegInstall -or $TestAppUpdate) {
    $TestDir = Join-Path $Dist 'test'
    New-Item -ItemType Directory -Path $TestDir -Force | Out-Null
    $Fake = Join-Path $TestDir 'FakeEngine.exe'
    $Tests = Join-Path $TestDir 'CoreTests.exe'
    Invoke-Compiler ($Common + @('/target:exe', "/out:$Fake", (Join-Path $Root 'tests\FakeEngine.cs')))
    Invoke-Compiler ($Common + @('/target:exe', "/out:$Tests") + @($References) + @((Join-Path $Root 'src\Core.cs'), (Join-Path $Root 'src\Threads.cs'), (Join-Path $Root 'src\Updates.cs'), (Join-Path $Root 'tests\CoreTests.cs')))
    $TestArgs = @($Fake)
    if ($TestDenoInstall) { $TestArgs += '--deno-install' }
    if ($TestFFmpegInstall) { $TestArgs += '--ffmpeg-install' }
    if ($TestAppUpdate) { $TestArgs += '--app-update-live' }
    & $Tests @TestArgs
    if ($LASTEXITCODE -ne 0) { throw 'Core tests failed.' }
    $Smoke = Start-Process -FilePath $Exe -ArgumentList '--smoke-test' -Wait -PassThru
    if ($Smoke.ExitCode -ne 0) {
        $Log = Join-Path ([IO.Path]::GetTempPath()) 'arkadia-smoke-error.txt'
        if (Test-Path -LiteralPath $Log) { Get-Content -LiteralPath $Log }
        throw "WPF smoke test failed: $($Smoke.ExitCode)"
    }
    & (Join-Path $Root 'scripts\Test-AppIcon.ps1') -Executable $Exe
    Write-Host 'Core, WPF update dialog (Install now and Later), and native icon smoke tests passed.' -ForegroundColor Green
}

if ($Launch) { Start-Process -FilePath $Exe }
