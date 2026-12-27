[CmdletBinding()]
param([Parameter(Mandatory)][string]$Msi)
$ErrorActionPreference = 'Stop'
$Msi = (Get-Item -LiteralPath $Msi).FullName
$installer = New-Object -ComObject WindowsInstaller.Installer
function Invoke-Com($Object,[string]$Name,[object[]]$Arguments) {
    $Object.GetType().InvokeMember($Name,'InvokeMethod',$null,$Object,$Arguments)
}
$db = Invoke-Com $installer 'OpenDatabase' @($Msi,0)
function Read-MsiRows([string]$Sql,[int]$Columns) {
    $view = Invoke-Com $db 'OpenView' @($Sql)
    try {
        $null = Invoke-Com $view 'Execute' @()
        while ($true) {
            $record = Invoke-Com $view 'Fetch' @()
            if ($null -eq $record) { break }
            $fields = for ($i=1; $i -le $Columns; $i++) {
                $record.GetType().InvokeMember('StringData','GetProperty',$null,$record,@($i))
            }
            [string]::Join('|',[string[]]$fields)
            [void][Runtime.InteropServices.Marshal]::ReleaseComObject($record)
        }
    }
    finally {
        $null = Invoke-Com $view 'Close' @()
        [void][Runtime.InteropServices.Marshal]::ReleaseComObject($view)
    }
}
try {
    $dialogs = @(Read-MsiRows 'SELECT `Dialog` FROM `Dialog`' 1)
    foreach ($name in @('WelcomeDlg','InstallDirDlg','ArkadiaOptionsDlg','VerifyReadyDlg','ProgressDlg','ExitDialog','MaintenanceWelcomeDlg','MaintenanceTypeDlg')) {
        if ($name -notin $dialogs) { throw "MSI is missing guided dialog: $name" }
    }
    $seq = @(Read-MsiRows 'SELECT `Action`,`Condition` FROM `InstallUISequence`' 2)
    foreach ($name in @('WelcomeDlg','MaintenanceWelcomeDlg','ProgressDlg','ExitDialog')) {
        if (!($seq | Where-Object { $_ -like "$name|*" })) { throw "MSI UI sequence is missing: $name" }
    }
    $events = @(Read-MsiRows 'SELECT `Dialog_`,`Control_`,`Event`,`Argument` FROM `ControlEvent`' 4)
    foreach ($event in @(
        'WelcomeDlg|Next|NewDialog|InstallDirDlg',
        'WelcomeDlg|Next|NewDialog|ArkadiaOptionsDlg',
        'InstallDirDlg|Next|NewDialog|ArkadiaOptionsDlg',
        'ArkadiaOptionsDlg|Next|NewDialog|VerifyReadyDlg',
        'MaintenanceWelcomeDlg|Next|NewDialog|MaintenanceTypeDlg',
        'MaintenanceTypeDlg|RepairButton|NewDialog|VerifyReadyDlg',
        'MaintenanceTypeDlg|RemoveButton|NewDialog|VerifyReadyDlg',
        'ExitDialog|Finish|DoAction|LaunchArkadia'
    )) {
        if ($event -notin $events) { throw "MSI is missing wizard navigation: $event" }
    }
    $props = @(Read-MsiRows 'SELECT `Property`,`Value` FROM `Property`' 2)
    if ('ARPPRODUCTICON|ArkadiaIcon.ico' -notin $props) { throw 'Installed Apps icon property missing.' }
    $icons = @(Read-MsiRows 'SELECT `Name` FROM `Icon`' 1)
    if ('ArkadiaIcon.ico' -notin $icons) { throw 'MSI icon resource missing.' }
    $shortcuts = @(Read-MsiRows 'SELECT `Shortcut`,`Icon_` FROM `Shortcut`' 2)
    foreach ($shortcut in @('StartMenuShortcut|ArkadiaIcon.ico','DesktopLink|ArkadiaIcon.ico')) {
        if ($shortcut -notin $shortcuts) { throw "Shortcut icon missing: $shortcut" }
    }
    Write-Host 'MSI wizard, maintenance confirmation, desktop option, finish launch and icon tables verified.'
}
finally {
    [void][Runtime.InteropServices.Marshal]::ReleaseComObject($db)
    [void][Runtime.InteropServices.Marshal]::ReleaseComObject($installer)
}
