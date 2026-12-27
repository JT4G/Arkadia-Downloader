[CmdletBinding()]
param([Parameter(Mandatory)][string]$Executable)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$path = (Get-Item -LiteralPath $Executable).FullName
$icon = [System.Drawing.Icon]::ExtractAssociatedIcon($path)
if ($null -eq $icon) { throw "No Windows icon embedded in $path" }
try {
    $bitmap = $icon.ToBitmap()
    try {
        $teal = 0; $dark = 0; $pixels = $bitmap.Width * $bitmap.Height
        for ($y = 0; $y -lt $bitmap.Height; $y++) {
            for ($x = 0; $x -lt $bitmap.Width; $x++) {
                $c = $bitmap.GetPixel($x,$y)
                if ($c.A -lt 128) { continue }
                if ($c.G -ge 140 -and $c.B -ge 100 -and $c.G -gt $c.B -and $c.G -ge ($c.R+45)) { $teal++ }
                if ($c.R -lt 65 -and $c.G -lt 95 -and $c.B -lt 110) { $dark++ }
            }
        }
        if ($teal -lt $pixels * 0.04 -or $dark -lt $pixels * 0.25) {
            throw "Windows extracted an unexpected/generic icon: teal=$teal dark=$dark total=$pixels"
        }
        Write-Host "Native Arkadia icon verified ($($bitmap.Width)x$($bitmap.Height), $teal teal pixels, $dark dark pixels)."
    }
    finally { $bitmap.Dispose() }
}
finally { $icon.Dispose() }
