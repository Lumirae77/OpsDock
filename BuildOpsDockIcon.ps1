param([string]$AccentHex = '#3979D6')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = $PSScriptRoot
$accent = [System.Drawing.ColorTranslator]::FromHtml($AccentHex)
$bmp = New-Object System.Drawing.Bitmap(256,256,[System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
$g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
$g.Clear([System.Drawing.Color]::Transparent)

# Arctic compass / command glyph: a polar star, command chevron and connected nodes.
$rect = New-Object System.Drawing.Rectangle(10,10,236,236)
$bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
    $rect,[System.Drawing.Color]::FromArgb(255,9,18,33),
    [System.Drawing.Color]::FromArgb(255,37,29,61),42)
$tile = New-Object System.Drawing.Drawing2D.GraphicsPath
$r=42
$tile.AddArc(10,10,$r,$r,180,90); $tile.AddArc(236-$r,10,$r,$r,270,90)
$tile.AddArc(236-$r,236-$r,$r,$r,0,90); $tile.AddArc(10,236-$r,$r,$r,90,90)
$tile.CloseFigure()
$g.FillPath($bg,$tile)

# Subtle polar orbit rings.
$ringPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(45,180,215,255),2)
$g.DrawEllipse($ringPen,35,35,186,186)
$ringPen2 = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(35,180,215,255),1)
$g.DrawEllipse($ringPen2,49,49,158,158)

# Compass star, four arms.
$star = New-Object System.Drawing.Drawing2D.GraphicsPath
$star.AddPolygon([System.Drawing.Point[]]@(
    [System.Drawing.Point]::new(128,45),[System.Drawing.Point]::new(141,108),
    [System.Drawing.Point]::new(205,128),[System.Drawing.Point]::new(141,141),
    [System.Drawing.Point]::new(128,211),[System.Drawing.Point]::new(115,141),
    [System.Drawing.Point]::new(51,128),[System.Drawing.Point]::new(115,108)
))
$starBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(55,$accent.R,$accent.G,$accent.B))
$g.FillPath($starBrush,$star)
$starPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(230,$accent.R,$accent.G,$accent.B),3)
$g.DrawPath($starPen,$star)

# Command prompt chevron and cursor, centered over the star.
$glyphPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255,238,245,255),13)
$glyphPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
$glyphPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
$g.DrawLine($glyphPen,86,99,116,126)
$g.DrawLine($glyphPen,116,126,86,153)
$g.DrawLine($glyphPen,132,153,169,153)

# Linked nodes at cardinal points, suggesting the remote connection.
$nodePen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(235,$accent.R,$accent.G,$accent.B),5)
$nodePen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
$nodePen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
$g.DrawLine($nodePen,169,87,193,68)
$g.DrawLine($nodePen,169,169,193,188)
$nodeBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255,105,215,230))
$g.FillEllipse($nodeBrush,184,57,20,20)
$g.FillEllipse($nodeBrush,184,179,20,20)
$g.FillEllipse((New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255,$accent.R,$accent.G,$accent.B))),119,119,18,18)

# Outer edge.
$edge = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(220,$accent.R,$accent.G,$accent.B),4)
$g.DrawPath($edge,$tile)

$pngStream = New-Object System.IO.MemoryStream
$bmp.Save($pngStream,[System.Drawing.Imaging.ImageFormat]::Png)
$png = $pngStream.ToArray()
$stream = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter($stream)
$writer.Write([UInt16]0); $writer.Write([UInt16]1); $writer.Write([UInt16]1)
$writer.Write([Byte]0); $writer.Write([Byte]0); $writer.Write([Byte]0); $writer.Write([Byte]0)
$writer.Write([UInt16]1); $writer.Write([UInt16]32)
$writer.Write([UInt32]$png.Length); $writer.Write([UInt32]22); $writer.Write($png)
[IO.File]::WriteAllBytes((Join-Path $root 'OpsDock.ico'),$stream.ToArray())
$bmp.Save((Join-Path $root 'OpsDock.png'),[System.Drawing.Imaging.ImageFormat]::Png)

$writer.Dispose(); $stream.Dispose(); $pngStream.Dispose()
$g.Dispose(); $bmp.Dispose()
$tile.Dispose(); $star.Dispose(); $bg.Dispose()
$ringPen.Dispose(); $ringPen2.Dispose(); $starPen.Dispose(); $starBrush.Dispose()
$glyphPen.Dispose(); $nodePen.Dispose(); $nodeBrush.Dispose(); $edge.Dispose()
Write-Output 'ICON_CREATED'