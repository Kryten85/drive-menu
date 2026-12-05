# Rebuilds DriveMenu.exe from DriveMenu.cs using the C# compiler built into Windows.
# Stop Drive Menu first (tray icon > Exit Drive Menu), then run:  powershell -ExecutionPolicy Bypass -File Build-DriveMenu.ps1
# By default DriveMenu.exe is written next to this script; use -OutDir to build somewhere else
# (e.g. when the source lives in WSL but the exe should stay on a normal Windows drive).
param([string]$OutDir = $PSScriptRoot)
$src = $PSScriptRoot
$dir = $OutDir
New-Item -ItemType Directory -Force $dir | Out-Null
$csc = "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$ico = Join-Path $dir 'DriveMenu.ico'

# Icon: the standard Windows hard-drive picture, saved at several sizes.
if (-not (Test-Path $ico)) {
    Add-Type -AssemblyName System.Drawing
    Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class IconGrab {
  [DllImport("user32.dll", CharSet=CharSet.Unicode)]
  public static extern uint PrivateExtractIcons(string f, int i, int cx, int cy, IntPtr[] h, uint[] id, uint n, uint fl);
}
'@
    $sizes = 256, 48, 32, 16
    $pngs = foreach ($z in $sizes) {
        $h = New-Object IntPtr[] 1; $id = New-Object uint32[] 1
        [void][IconGrab]::PrivateExtractIcons("$env:SystemRoot\System32\imageres.dll", 27, $z, $z, $h, $id, 1, 0)
        $bmp = [System.Drawing.Icon]::FromHandle($h[0]).ToBitmap()
        $ms = New-Object IO.MemoryStream; $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); ,$ms.ToArray()
    }
    $fs = [IO.File]::Create($ico); $w = New-Object IO.BinaryWriter $fs
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
    $off = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $z = $sizes[$i]; $d = if ($z -ge 256) { 0 } else { $z }
        $w.Write([byte]$d); $w.Write([byte]$d); $w.Write([byte]0); $w.Write([byte]0)
        $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$off)
        $off += $pngs[$i].Length
    }
    foreach ($p in $pngs) { $w.Write($p) }
    $w.Close(); $fs.Close()
}

& $csc /nologo /target:winexe /optimize+ "/out:$dir\DriveMenu.exe" "/win32icon:$ico" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:Microsoft.VisualBasic.dll "$src\DriveMenu.cs"
if ($LASTEXITCODE -eq 0) { "Built $dir\DriveMenu.exe" } else { "Build failed" }
