# Builds "RDO-COLT.exe" with the compiler included in Windows. Nothing to install.
param([string]$Out = (Join-Path (Split-Path $PSScriptRoot) 'RDO-COLT.exe'))
$ErrorActionPreference = 'Stop'
$fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$src = $PSScriptRoot

if (-not (Test-Path "$src\app.ico")) {
    # A gold star on a dark red badge, saved as a PNG-based icon.
    Add-Type -AssemblyName System.Drawing
    $images = foreach ($size in 16, 32, 48, 256) {
        $bmp = New-Object Drawing.Bitmap $size, $size
        $g = [Drawing.Graphics]::FromImage($bmp); $g.SmoothingMode = 'AntiAlias'
        $g.FillEllipse((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(150, 32, 24))), 0, 0, $size - 1, $size - 1)
        $points = 0..9 | ForEach-Object {
            $r = $size * $(if ($_ % 2) { 0.16 } else { 0.38 }); $a = [Math]::PI * ($_ / 5 - 0.5)
            New-Object Drawing.PointF ([single]($size / 2 + $r * [Math]::Cos($a))), ([single]($size / 2 + $r * [Math]::Sin($a)))
        }
        $g.FillPolygon((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(236, 196, 120))), [Drawing.PointF[]]$points)
        $ms = New-Object IO.MemoryStream; $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $g.Dispose(); $bmp.Dispose()
        [pscustomobject]@{ Size = $size; Data = $ms.ToArray() }
    }
    $w = New-Object IO.BinaryWriter ([IO.File]::Create("$src\app.ico"))
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$images.Count)
    $offset = 6 + 16 * $images.Count
    foreach ($i in $images) {
        $b = [byte]($i.Size % 256); $w.Write($b); $w.Write($b); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32)
        $w.Write([uint32]$i.Data.Length); $w.Write([uint32]$offset); $offset += $i.Data.Length
    }
    foreach ($i in $images) { $w.Write([byte[]]$i.Data) }
    $w.Close()
}

$refs = "$fx\WPF\PresentationFramework.dll", "$fx\WPF\PresentationCore.dll", "$fx\WPF\WindowsBase.dll", 'System.Xaml.dll', 'System.Web.Extensions.dll', 'System.Windows.Forms.dll', 'System.Drawing.dll', 'System.Core.dll', 'Microsoft.CSharp.dll'
& "$fx\csc.exe" /nologo /codepage:65001 /target:winexe /optimize+ /warn:4 "/out:$Out" "/win32icon:$src\app.ico" "/win32manifest:$src\app.manifest" `
    ($refs | ForEach-Object { "/r:$_" }) `
    "/resource:$src\Theme.xaml,Theme.xaml" "/resource:$src\Main.xaml,Main.xaml" "/resource:$src\Dialog.xaml,Dialog.xaml" "/resource:$src\app.ico,app.ico" `
    "$src\Core.cs" "$src\App.cs"
if ($LASTEXITCODE) { throw "Build failed." }
Get-Item $Out | Select-Object Name, Length
