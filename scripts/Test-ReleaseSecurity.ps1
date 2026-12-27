[CmdletBinding()]
param(
    [string]$Executable = (Join-Path $PSScriptRoot '..\dist\Arkadia Downloader.exe'),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\dist\release'),
    [switch]$RequireSignature,
    [string]$ExpectedSignerThumbprint
)

$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Release verification requires Windows and Microsoft Defender Antivirus.' }

# Fail closed: never overwrite a previous verified distribution or reuse its report.
if (Test-Path -LiteralPath $OutputDirectory) { throw "Release output already exists: $OutputDirectory. Use a fresh output directory." }
$Source = Get-Item -LiteralPath $Executable
if ($Source.PSIsContainer -or $Source.Extension -notin @('.exe', '.msi')) { throw 'Expected a Windows executable or MSI installer.' }
$ReleaseDirectory = New-Item -ItemType Directory -Path $OutputDirectory
$ReleaseExe = Join-Path $ReleaseDirectory.FullName $Source.Name
Copy-Item -LiteralPath $Source.FullName -Destination $ReleaseExe

$HashBefore = (Get-FileHash -LiteralPath $ReleaseExe -Algorithm SHA256).Hash.ToLowerInvariant()
$Signature = Get-AuthenticodeSignature -LiteralPath $ReleaseExe
if ($ExpectedSignerThumbprint) { $RequireSignature = $true }
if ($Signature.Status -eq 'NotSigned') {
    if ($RequireSignature) { throw 'An Authenticode signature is required for this release.' }
    Write-Host 'Authenticode: unsigned build (no publisher certificate configured).'
}
elseif ($Signature.Status -eq 'Valid') {
    if (-not $Signature.TimeStamperCertificate) { throw 'Signed release has no trusted timestamp.' }
    if ($ExpectedSignerThumbprint -and $Signature.SignerCertificate.Thumbprint -ne ($ExpectedSignerThumbprint -replace '\s','')) {
        throw 'Authenticode signer does not match the configured certificate.'
    }
    Write-Host "Authenticode: valid, timestamped signature from $($Signature.SignerCertificate.Subject)"
}
else { throw "Authenticode verification failed: $($Signature.Status)" }

# Use Defender's own CLI rather than relying on real-time monitoring. Hosted
# runners may have real-time scanning disabled or broad path exclusions.
$Status = Get-MpComputerStatus
if (-not $Status.AMServiceEnabled -or -not $Status.AntivirusEnabled) {
    throw 'Microsoft Defender Antivirus engine or service is unavailable. Release blocked.'
}
$Platform = Join-Path $env:ProgramData 'Microsoft\Windows Defender\Platform'
$Scanner = $null
if (Test-Path -LiteralPath $Platform) {
    $Scanner = Get-ChildItem -LiteralPath $Platform -Directory |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'MpCmdRun.exe') -PathType Leaf } |
        Sort-Object { try { [version]($_.Name -split '-')[0] } catch { [version]'0.0' } } -Descending |
        Select-Object -First 1 |
        ForEach-Object { Join-Path $_.FullName 'MpCmdRun.exe' }
}
if (-not $Scanner) { $Scanner = Join-Path $env:ProgramFiles 'Windows Defender\MpCmdRun.exe' }
if (-not (Test-Path -LiteralPath $Scanner -PathType Leaf)) { throw 'Microsoft Defender command-line scanner is unavailable.' }

Write-Host 'Updating Microsoft Defender security intelligence...'
& $Scanner -SignatureUpdate -MMPC
if ($LASTEXITCODE -ne 0) { throw "Defender security intelligence update failed (exit $LASTEXITCODE)." }
$Status = Get-MpComputerStatus
if (-not $Status.AMServiceEnabled -or -not $Status.AntivirusEnabled -or
    -not $Status.AntivirusSignatureVersion -or -not $Status.AntivirusSignatureLastUpdated) {
    throw 'Unable to verify Microsoft Defender security intelligence.'
}
$SignatureAge = ((Get-Date) - [datetime]$Status.AntivirusSignatureLastUpdated).TotalDays
if ($SignatureAge -gt 3) { throw "Defender security intelligence is stale (age $([math]::Round($SignatureAge, 1)) days)." }

Write-Host "Scanning exact release executable with Defender $($Status.AntivirusSignatureVersion)..."
# Microsoft documents this custom-scan flag as ignoring file exclusions and
# reporting detections without remediation. On any nonzero result we block
# publication; we never modify or disable any host security setting.
$ScanOutput = @(& $Scanner -Scan -ScanType 3 -File $ReleaseExe -DisableRemediation 2>&1)
$ScanExit = $LASTEXITCODE
$ScanOutput | ForEach-Object { Write-Host $_ }
if ($ScanExit -ne 0) { throw "Defender reported a detection or scan error (exit $ScanExit). Release blocked." }
$ScanText = ($ScanOutput | Out-String).Trim()
if ($ScanText -notmatch '(?im)^\s*Scan finished\.?\s*$') {
    throw 'Defender did not report that the scan completed. Release blocked.'
}
if (-not (Test-Path -LiteralPath $ReleaseExe -PathType Leaf)) { throw 'Scanned executable is missing.' }
$HashAfter = (Get-FileHash -LiteralPath $ReleaseExe -Algorithm SHA256).Hash.ToLowerInvariant()
if ($HashBefore -cne $HashAfter) { throw 'Executable changed during verification. Release blocked.' }

# Checksums cover the exact scanned bytes (and any future Authenticode signature).
$ChecksumFile = Join-Path $ReleaseDirectory.FullName 'SHA256SUMS.txt'
"$HashAfter  $($Source.Name)" | Set-Content -LiteralPath $ChecksumFile -Encoding ASCII
$Report = [ordered]@{
    file = $Source.Name
    sha256 = $HashAfter
    source_commit = $env:GITHUB_SHA
    checked_utc = (Get-Date).ToUniversalTime().ToString('o')
    authenticode = $Signature.Status.ToString()
    signer = if ($Signature.SignerCertificate) { $Signature.SignerCertificate.Subject } else { $null }
    scanner = 'Microsoft Defender Antivirus'
    scan = 'custom on-demand scan of this executable, ignoring file exclusions'
    result = 'No malware detected by this scan'
    scan_exit_code = $ScanExit
    engine_version = $Status.AMEngineVersion
    intelligence_version = $Status.AntivirusSignatureVersion
    intelligence_updated_utc = ([datetime]$Status.AntivirusSignatureLastUpdated).ToUniversalTime().ToString('o')
    scan_output = $ScanText
    limitations = 'A successful scan and matching checksum do not guarantee a file is safe or override security warnings.'
}
$Report | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $ReleaseDirectory.FullName 'SECURITY-REPORT.json') -Encoding UTF8
Write-Host "Defender clean scan and SHA-256 verified: $HashAfter"
Write-Host "Release package: $($ReleaseDirectory.FullName)"
