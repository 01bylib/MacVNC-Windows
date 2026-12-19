# Generate a multi-resolution Windows icon from a 64 unit drawing.
Add-Type -AssemblyName System.Drawing
function New-Squircle([float]$x,[float]$y,[float]$w,[float]$h,[float]$r) {
    $p = [Drawing.Drawing2D.GraphicsPath]::new()
    $d = $r * 2
    $p.AddArc($x,$y,$d,$d,180,90)
    $p.AddArc(($x+$w-$d),$y,$d,$d,270,90)
    $p.AddArc(($x+$w-$d),($y+$h-$d),$d,$d,0,90)
    $p.AddArc($x,($y+$h-$d),$d,$d,90,90)
    $p.CloseFigure()
    return $p
}
$sizes = @(16,24,32,48,64,128,256)
$writer = [IO.BinaryWriter]::new([IO.File]::Create("$PSScriptRoot\..\assets\MacVNC.ico"))
$writer.Write([uint16]0)
$writer.Write([uint16]1)
$writer.Write([uint16]$sizes.Length)
$offset = 6 + $sizes.Length * 16
$chunks = @()
foreach ($n in $sizes) {
    $b = [Drawing.Bitmap]::new($n,$n)
    $g = [Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode = 'AntiAlias'
    $g.ScaleTransform(($n/64.0),($n/64.0))
    $mint = [Drawing.ColorTranslator]::FromHtml('#77F1CF')
    $aqua = [Drawing.ColorTranslator]::FromHtml('#42CCD1')
    $p = [Drawing.Drawing2D.LinearGradientBrush]::new([Drawing.Point]::new(10,4),[Drawing.Point]::new(56,64),$mint,$aqua)
    $g.FillPath($p,(New-Squircle 0 0 64 64 16))
    $ink = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#09243A'))
    $pen = [Drawing.Pen]::new($ink,4.4)
    $pen.StartCap = $pen.EndCap = 'Round'
    $g.DrawPath($pen,(New-Squircle 11 14 42 30 5))
    $g.DrawLine($pen,23,51,33,51)
    $g.DrawLine($pen,29,44,29,51)
    $g.FillEllipse($p,31,29,29,28)
    $g.FillPolygon($ink,[Drawing.Point[]]@([Drawing.Point]::new(32,29),[Drawing.Point]::new(56,38),[Drawing.Point]::new(46,42),[Drawing.Point]::new(42,53)))
    $ms = [IO.MemoryStream]::new()
    $b.Save($ms,[Drawing.Imaging.ImageFormat]::Png)
    $chunks += ,$ms.ToArray()
    $writer.Write([byte]($n%256))
    $writer.Write([byte]($n%256))
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]32)
    $writer.Write([uint32]$ms.Length)
    $writer.Write([uint32]$offset)
    $offset += $ms.Length
    $ms.Dispose()
    $pen.Dispose()
    $p.Dispose()
    $ink.Dispose()
    $b.Dispose()
    $g.Dispose()
}
foreach ($chunk in $chunks) { $writer.Write([byte[]]$chunk) }
$writer.Dispose()
