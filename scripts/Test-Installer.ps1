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
Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/JT4G/Arkadia-Downloader/releases/download/v0.4.3/Arkadia-Downloader-Setup-x64.msi' -OutFile $oldMsi
if ((Get-FileHash -LiteralPath $oldMsi -Algorithm SHA256).Hash.ToLowerInvariant() -cne '94297c98b5297d4bcf5d5d723ddfc85e719916e50163c23ce069e26409ee1860') {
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
# Windows Installer caches the icon for shortcuts and Installed Apps in the
# product-specific installer directory. Check the actual registered asset.
$expectedIconHash = '847936bb9df2237c28ceede65c3b6d8d1747bfed366910d3761aaa0a87f0698e'
function Assert-OfficialIcon([string]$Location, [string]$Label) {
    $path = [Environment]::ExpandEnvironmentVariables(($Location -replace ',\s*-?\d+\s*$','').Trim().Trim('"'))
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing $Label icon: $Location" }
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $expectedIconHash) {
        throw "$Label does not point to the exact official Arkadia ICO: $path"
    }
    Write-Host "Official crest verified for $Label."
}
function Assert-InstalledAppsIcon {
    # ARPPRODUCTICON is the official MSI property for the Add/Remove Programs
    # icon. The per-user registered product exposes it via ProductInfo even
    # when the generic uninstall registry key has no DisplayIcon value.
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $db = $null; $view = $null; $record = $null
    try {
        $db = $installer.GetType().InvokeMember('OpenDatabase','InvokeMethod',$null,$installer,@($Msi,0))
        $view = $db.GetType().InvokeMember('OpenView','InvokeMethod',$null,$db,@('SELECT `Value` FROM `Property` WHERE `Property` = ''ProductCode'''))
        $null = $view.GetType().InvokeMember('Execute','InvokeMethod',$null,$view,@())
        $record = $view.GetType().InvokeMember('Fetch','InvokeMethod',$null,$view,@())
        if ($null -eq $record) { throw 'MSI ProductCode missing.' }
        $code = $record.GetType().InvokeMember('StringData','GetProperty',$null,$record,@(1))
        $name = $installer.GetType().InvokeMember('ProductInfo','GetProperty',$null,$installer,@($code,'InstalledProductName'))
        $version = $installer.GetType().InvokeMember('ProductInfo','GetProperty',$null,$installer,@($code,'VersionString'))
        if ($name -ne 'Arkadia Downloader' -or $version -notmatch '^0\.4\.4(?:\.0)?$') {
            throw "Unexpected installed registration: $name $version"
        }
        $icon = $installer.GetType().InvokeMember('ProductInfo','GetProperty',$null,$installer,@($code,'ProductIcon'))
        if ([string]::IsNullOrWhiteSpace($icon)) { throw 'Registered MSI product icon is missing.' }
        Write-Host "Windows Installer registered ProductIcon: $icon"
        Assert-OfficialIcon $icon 'Windows Installed Apps (registered MSI ProductIcon)'
        # Where Windows also creates a DisplayIcon for this exact ProductCode,
        # verify it too. Do not manufacture/alter the OS uninstall registry.
        foreach ($key in @(
            "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$code",
            "HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$code"
        )) {
            $entry = Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue
            if ($entry -and $entry.DisplayIcon) {
                Assert-OfficialIcon $entry.DisplayIcon 'Windows Installed Apps (DisplayIcon)'
            }
        }
    }
    finally {
        if ($record) { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($record) }
        if ($view) {
            $null = $view.GetType().InvokeMember('Close','InvokeMethod',$null,$view,@())
            [void][Runtime.InteropServices.Marshal]::ReleaseComObject($view)
        }
        if ($db) { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($db) }
        [void][Runtime.InteropServices.Marshal]::ReleaseComObject($installer)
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
            Assert-OfficialIcon $shortcut.IconLocation "shortcut $link"
        }
    } finally { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($shell) }
    Assert-InstalledAppsIcon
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
    Assert-InstalledAppsIcon
    Invoke-Msi '/x' $Msi (Join-Path $logDir 'msi-custom-uninstall.log')
    if ((Test-Path -LiteralPath $customExe) -or !(Test-Path -LiteralPath $fixture)) { throw 'Custom installation did not uninstall safely.' }
    Write-Host 'Actual v0.4.3 upgrade, icons, custom directory, optional desktop shortcut, verified executable, repair and safe uninstall passed.'
}
finally {
    # This is CI-only and the initial clean-user guard prevents touching a real installation.
    if (Test-Path -LiteralPath $fixture) { Remove-Item -LiteralPath $fixture -Force }
}
