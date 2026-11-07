# make-icon.ps1 - draws NightShift.ico (a moon and a star on a dark blue square). Run once; the .ico is kept in the repo.
Add-Type -AssemblyName System.Drawing                                   # the drawing tools
$out = Join-Path (Split-Path $PSScriptRoot -Parent) 'NightShift.ico'    # where the icon goes
$sizes = 256, 48, 32, 16                                                # the sizes Windows uses
$pngs = foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s                      # an empty square picture
    $g = [System.Drawing.Graphics]::FromImage($bmp)                     # something to draw with
    $g.SmoothingMode = 'AntiAlias'                                      # smooth edges
    $g.Clear([System.Drawing.Color]::Transparent)                       # see-through background
    $bg = [System.Drawing.Color]::FromArgb(255, 24, 32, 72)             # dark night blue
    $moon = [System.Drawing.Color]::FromArgb(255, 255, 214, 102)        # warm moon yellow
    $r = [float]($s * 0.22); $w = [float]($s - 1)                       # corner size and width
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath            # a rounded square
    $path.AddArc(0, 0, 2 * $r, 2 * $r, 180, 90)
    $path.AddArc($w - 2 * $r, 0, 2 * $r, 2 * $r, 270, 90)
    $path.AddArc($w - 2 * $r, $w - 2 * $r, 2 * $r, 2 * $r, 0, 90)
    $path.AddArc(0, $w - 2 * $r, 2 * $r, 2 * $r, 90, 90)
    $path.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush $bg), $path)      # paint the square
    $d = [float]($s * 0.58); $x = [float]($s * 0.14); $y = [float]($s * 0.20)
    $g.FillEllipse((New-Object System.Drawing.SolidBrush $moon), $x, $y, $d, $d)                                        # a full moon...
    $g.FillEllipse((New-Object System.Drawing.SolidBrush $bg), [float]($x + $s * 0.20), [float]($y - $s * 0.07), $d, $d)  # ...cut by a blue circle = crescent
    $st = [float]($s * 0.13)
    $g.FillEllipse((New-Object System.Drawing.SolidBrush $moon), [float]($s * 0.66), [float]($s * 0.60), $st, $st)      # a star
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)           # the picture as PNG bytes
    $bmp.Dispose()
    , $ms.ToArray()
}
$bw = New-Object System.IO.BinaryWriter ([System.IO.File]::Create($out))      # write the .ico file
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)   # header: "icon file, N pictures"
$offset = 6 + 16 * $sizes.Count                                         # pictures start after the header and list
for ($i = 0; $i -lt $sizes.Count; $i++) {                               # the list: size and position of each picture
    $b = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }              # 256 is written as 0
    $bw.Write([byte]$b); $bw.Write([byte]$b); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$pngs[$i].Length); $bw.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $bw.Write($p) }                                 # then the pictures
$bw.Close()
"icon written: $out"
