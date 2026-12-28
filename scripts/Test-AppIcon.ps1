[CmdletBinding()]
param([Parameter(Mandatory)][string]$Executable)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Split-Path $PSScriptRoot -Parent
$path = (Get-Item -LiteralPath $Executable).FullName
$ico = Join-Path $root 'assets\Arkadia.ico'
$png = Join-Path $root 'assets\Arkadia.png'
$icoHash = '847936bb9df2237c28ceede65c3b6d8d1747bfed366910d3761aaa0a87f0698e'
$pngHash = 'eda69a026c716aae3f5c9f48c3aeee655f883769af916249ec7a32e6faa73fa0'
if ((Get-FileHash -LiteralPath $ico -Algorithm SHA256).Hash -ne $icoHash -or
    (Get-FileHash -LiteralPath $png -Algorithm SHA256).Hash -ne $pngHash) {
    throw 'The source branding does not match the approved Arkadia brand kit.'
}
# Compare the actual PE group icon and every RT_ICON byte with the approved
# ICO frames. Read resources as data; never execute the EXE under test.
if (-not ('ArkadiaIconResources' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices;

public static class ArkadiaIconResources
{
    private delegate bool ResourceCallback(IntPtr module, IntPtr type, IntPtr name, IntPtr param);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
    [DllImport("kernel32.dll", EntryPoint = "EnumResourceNamesW", SetLastError = true)]
    private static extern bool EnumResourceNames(IntPtr module, IntPtr type, ResourceCallback callback, IntPtr param);
    [DllImport("kernel32.dll", EntryPoint = "FindResourceW", SetLastError = true)]
    private static extern IntPtr FindResource(IntPtr module, IntPtr name, IntPtr type);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LoadResource(IntPtr module, IntPtr resource);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LockResource(IntPtr resource);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SizeofResource(IntPtr module, IntPtr resource);
    [DllImport("kernel32.dll")]
    private static extern bool FreeLibrary(IntPtr module);

    private static byte[] Read(IntPtr module, IntPtr name, int type)
    {
        IntPtr info = FindResource(module, name, new IntPtr(type));
        if (info == IntPtr.Zero) throw new InvalidDataException("Missing PE icon resource.");
        int length = checked((int)SizeofResource(module, info));
        IntPtr data = LockResource(LoadResource(module, info));
        if (length <= 0 || data == IntPtr.Zero) throw new InvalidDataException("Unreadable PE icon resource.");
        byte[] result = new byte[length];
        Marshal.Copy(data, result, 0, length);
        return result;
    }

    public static int Verify(string path, byte[] ico)
    {
        int count = BitConverter.ToUInt16(ico, 4);
        if (count != 7) throw new InvalidDataException("Expected seven approved icon sizes.");
        IntPtr module = LoadLibraryEx(path, IntPtr.Zero, 0x22);
        if (module == IntPtr.Zero) throw new InvalidDataException("Could not map EXE as resources.");
        try
        {
            bool match = false;
            ResourceCallback callback = delegate(IntPtr handle, IntPtr type, IntPtr name, IntPtr param)
            {
                try
                {
                    byte[] group = Read(handle, name, 14);
                    if (group.Length < 6 + 14 * count || BitConverter.ToUInt16(group, 4) != count) return true;
                    for (int i = 0; i < count; i++)
                    {
                        int source = 6 + i * 16;
                        int size = BitConverter.ToInt32(ico, source + 8);
                        int offset = BitConverter.ToInt32(ico, source + 12);
                        bool found = false;
                        for (int j = 0; j < count; j++)
                        {
                            int target = 6 + j * 14;
                            if (group[target] != ico[source] || group[target + 1] != ico[source + 1] ||
                                BitConverter.ToInt32(group, target + 8) != size) continue;
                            byte[] payload = Read(handle, new IntPtr(BitConverter.ToUInt16(group, target + 12)), 3);
                            if (payload.Length != size) continue;
                            bool identical = true;
                            for (int k = 0; k < size; k++)
                                if (payload[k] != ico[offset + k]) { identical = false; break; }
                            if (identical) { found = true; break; }
                        }
                        if (!found) return true;
                    }
                    match = true;
                }
                catch (Exception) { }
                return true;
            };
            EnumResourceNames(module, new IntPtr(14), callback, IntPtr.Zero);
            if (!match) throw new InvalidDataException("The EXE icon resources do not match the official crest.");
            return count;
        }
        finally { FreeLibrary(module); }
    }
}
'@
}
$count = [ArkadiaIconResources]::Verify($path, [IO.File]::ReadAllBytes($ico))
# The WPF header, title bar and update dialog all use this embedded PNG.
$assembly = [Reflection.Assembly]::ReflectionOnlyLoad([IO.File]::ReadAllBytes($path))
$stream = $assembly.GetManifestResourceStream('Arkadia.Brand.png')
if ($null -eq $stream) { throw 'The official app crest resource is missing.' }
$sha = [Security.Cryptography.SHA256]::Create()
try {
    $hash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','').ToLowerInvariant()
    if ($hash -ne $pngHash) { throw 'The embedded app crest does not match the approved PNG.' }
} finally { $stream.Dispose(); $sha.Dispose() }
$icon = [Drawing.Icon]::ExtractAssociatedIcon($path)
if ($null -eq $icon) { throw 'Windows could not extract the associated application icon.' }
try {
    $bitmap = $icon.ToBitmap()
    try {
        if ($bitmap.Width -lt 16 -or $bitmap.Height -lt 16) { throw 'Windows returned an invalid icon.' }
        Write-Host "Official Arkadia crest verified: exact $count PE frames, embedded PNG and Windows icon ($($bitmap.Width)x$($bitmap.Height))."
    } finally { $bitmap.Dispose() }
} finally { $icon.Dispose() }
