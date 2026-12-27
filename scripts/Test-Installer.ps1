[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Msi,
    [Parameter(Mandatory)][string]$Executable
)
$ErrorActionPreference = 'Stop'
$Msi = (Get-Item -LiteralPath $Msi).FullName
$Executable = (Get-Item -LiteralPath $Executable).FullName
$Root = Split-Path $PSScriptRoot -Parent
$installDir = Join-Path $env:LOCALAPPDATA 'Programs\Arkadia Downloader'
$installedExe = Join-Path $installDir 'Arkadia Downloader.exe'
$registry = 'HKCU:\Software\JT4G\Arkadia Downloader'
$menu = Join-Path ([Environment]::GetFolderPath('Programs')) 'Arkadia Downloader\Arkadia Downloader.lnk'
if ((Test-Path $installDir) -or (Test-Path $registry)) { throw 'Installer smoke test requires a clean test user; refusing to modify an existing installation.' }
$oldDir = Join-Path $Root 'dist\test\previous-msi'
& (Join-Path $Root 'Build-Installer.ps1') -Version '0.3.99' -Executable $Executable -OutputDirectory $oldDir
$oldMsi = Join-Path $oldDir 'Arkadia-Downloader-Setup-x64.msi'
function Invoke-Msi([string]$Operation, [string]$Path, [string]$Log) {
    $arguments = "$Operation `"$Path`" /qn /norestart /L*v `"$Log`""
    $result = Start-Process -FilePath "$env:WINDIR\System32\msiexec.exe" -ArgumentList $arguments -Wait -PassThru
    if ($result.ExitCode -ne 0) {
        Get-Content -LiteralPath $Log -Tail 90
        throw "Windows Installer failed ($($result.ExitCode)): $Operation"
    }
}
$logDir = Join-Path $Root 'dist\test'
$fixture = Join-Path $installDir 'tools\upgrade-test.txt'
try {
    Invoke-Msi '/i' $oldMsi (Join-Path $logDir 'msi-old.log')
    if (!(Test-Path -LiteralPath $installedExe)) { throw 'Previous MSI did not install the executable.' }
    New-Item -ItemType Directory -Path (Split-Path $fixture -Parent) -Force | Out-Null
    'must survive upgrade and uninstall' | Set-Content -LiteralPath $fixture
    Invoke-Msi '/i' $Msi (Join-Path $logDir 'msi-upgrade.log')
    if (!(Test-Path -LiteralPath $fixture) -or !(Test-Path -LiteralPath $menu)) { throw 'Upgrade did not preserve tools or Start menu shortcut.' }
    if ((Get-ItemProperty -LiteralPath $registry).InstallDirectory.TrimEnd('\') -ne $installDir) { throw 'Installation marker was not registered.' }
    if ((Get-FileHash -LiteralPath $installedExe).Hash -ne (Get-FileHash -LiteralPath $Executable).Hash) { throw 'Installed executable differs from the verified portable executable.' }
    $smoke = Start-Process -FilePath $installedExe -ArgumentList '--smoke-test' -Wait -PassThru
    if ($smoke.ExitCode -ne 0) { throw 'Installed app smoke test failed.' }
    Invoke-Msi '/x' $Msi (Join-Path $logDir 'msi-uninstall.log')
    if ((Test-Path -LiteralPath $installedExe) -or (Test-Path -LiteralPath $menu) -or !(Test-Path -LiteralPath $fixture)) {
        throw 'Uninstall failed or removed unmanaged user tools.'
    }
    Write-Host 'MSI installation, major upgrade, verified executable, shortcut, startup, and safe uninstall passed.'
}
finally {
    # This is CI-only and the initial clean-user guard prevents touching a real installation.
    if (Test-Path -LiteralPath $fixture) { Remove-Item -LiteralPath $fixture -Force }
}
