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
$desktop = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'Arkadia Downloader.lnk'
if ((Test-Path $installDir) -or (Test-Path $registry) -or (Test-Path $desktop) -or (Test-Path $menu)) { throw 'Installer smoke test requires a clean test user; refusing to modify an existing installation.' }
$oldDir = Join-Path $Root 'dist\test\previous-msi'
New-Item -ItemType Directory -Path $oldDir -Force | Out-Null
$oldMsi = Join-Path $oldDir 'Arkadia-Downloader-Setup-x64.msi'
# Test the real prior public package users already have, not a fabricated
# installer of the new version. Verify its previously published SHA-256.
Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/JT4G/Arkadia-Downloader/releases/download/v0.4.1/Arkadia-Downloader-Setup-x64.msi' -OutFile $oldMsi
if ((Get-FileHash -LiteralPath $oldMsi -Algorithm SHA256).Hash.ToLowerInvariant() -cne '8489bf54c1f8234cb0891fd33af4a14af8306eb93d6f3d12a44d980473291038') {
    throw 'The previous verified MSI did not match its original published digest.'
}
function Invoke-Msi([string]$Operation, [string]$Path, [string]$Log, [string]$Extra = '') {
    $arguments = "$Operation `"$Path`" /qn /norestart /L*v `"$Log`" $Extra"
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
    Invoke-Msi '/i' $Msi (Join-Path $logDir 'msi-upgrade.log') 'DESKTOP_SHORTCUT=1'
    if (!(Test-Path -LiteralPath $fixture) -or !(Test-Path -LiteralPath $menu)) { throw 'Upgrade did not preserve tools or Start menu shortcut.' }
    if (!(Test-Path -LiteralPath $desktop)) { throw 'Selected desktop shortcut was not installed.' }
    $shell = New-Object -ComObject WScript.Shell
    try {
        foreach ($link in @($menu,$desktop)) {
            $shortcut = $shell.CreateShortcut($link)
            if ($shortcut.TargetPath -ne $installedExe) { throw "Incorrect shortcut target: $link" }
            if ($shortcut.IconLocation -notmatch '(?i)ArkadiaIcon\.ico') { throw "Shortcut does not use the Arkadia icon: $link" }
        }
    } finally { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($shell) }
    & (Join-Path $PSScriptRoot 'Test-AppIcon.ps1') -Executable $installedExe
    if ((Get-ItemProperty -LiteralPath $registry).InstallDirectory.TrimEnd('\') -ne $installDir) { throw 'Installation marker was not registered.' }
    if ((Get-FileHash -LiteralPath $installedExe).Hash -ne (Get-FileHash -LiteralPath $Executable).Hash) { throw 'Installed executable differs from the verified portable executable.' }
    $smoke = Start-Process -FilePath $installedExe -ArgumentList '--smoke-test' -Wait -PassThru
    if ($smoke.ExitCode -ne 0) { throw 'Installed app smoke test failed.' }
    # Emulate a missing program file and ensure repair restores downloaded tools
    # unchanged while recreating the exact verified program.
    Remove-Item -LiteralPath $installedExe -Force
    Invoke-Msi '/fa' $Msi (Join-Path $logDir 'msi-repair.log')
    if ((Get-FileHash -LiteralPath $installedExe).Hash -ne (Get-FileHash -LiteralPath $Executable).Hash -or
        !(Test-Path -LiteralPath $fixture) -or !(Test-Path -LiteralPath $desktop)) { throw 'Repair did not restore the app or preserve user tools/options.' }
    Invoke-Msi '/x' $Msi (Join-Path $logDir 'msi-uninstall.log')
    if ((Test-Path -LiteralPath $installedExe) -or (Test-Path -LiteralPath $menu) -or (Test-Path -LiteralPath $desktop) -or !(Test-Path -LiteralPath $fixture)) {
        throw 'Uninstall failed or removed unmanaged user tools.'
    }
    # A separate clean installation exercises the selectable destination and
    # optional desktop shortcut (unchecked by default).
    $customDir = Join-Path $env:LOCALAPPDATA ('Arkadia installer test ' + [guid]::NewGuid().ToString('N'))
    Invoke-Msi '/i' $Msi (Join-Path $logDir 'msi-custom.log') "INSTALLFOLDER=`"$customDir`""
    $customExe = Join-Path $customDir 'Arkadia Downloader.exe'
    if (!(Test-Path -LiteralPath $customExe) -or (Test-Path -LiteralPath $desktop) -or
        (Get-ItemProperty -LiteralPath $registry).InstallDirectory.TrimEnd('\') -ne $customDir) {
        throw 'Custom destination or default desktop-shortcut preference failed.'
    }
    Invoke-Msi '/x' $Msi (Join-Path $logDir 'msi-custom-uninstall.log')
    if ((Test-Path -LiteralPath $customExe) -or !(Test-Path -LiteralPath $fixture)) { throw 'Custom installation did not uninstall safely.' }
    Write-Host 'Actual v0.4.1 upgrade, icons, custom directory, optional desktop shortcut, verified executable, repair and safe uninstall passed.'
}
finally {
    # This is CI-only and the initial clean-user guard prevents touching a real installation.
    if (Test-Path -LiteralPath $fixture) { Remove-Item -LiteralPath $fixture -Force }
}
