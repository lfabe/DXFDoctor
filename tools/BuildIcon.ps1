# Render the WPF brand geometry into a multi-resolution Windows icon without a window.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework,System.Drawing
$assets = Join-Path $PSScriptRoot '../Desktop/Assets'
$xaml = Get-Content -LiteralPath (Join-Path $assets 'Brand.xaml') -Raw
$mark = [Windows.Markup.XamlReader]::Parse($xaml)['DoctorMark']
$sizes = 16,20,24,32,40,48,64,96,128,256
$output = [IO.MemoryStream]::new()
$writer = [IO.BinaryWriter]::new($output)
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    foreach ($size in $sizes) {
        $image = [Drawing.Bitmap]::new($size, $size)
        $g = [Drawing.Graphics]::FromImage($image)
        $frame = [IO.MemoryStream]::new()
        try {
            $g.SmoothingMode = 'AntiAlias'
            $g.PixelOffsetMode = 'Half'
            $g.ScaleTransform($size / $mark.Width, $size / $mark.Height)
            foreach ($part in $mark.Drawing.Children) {
                $geo = $part.Geometry.GetFlattenedPathGeometry(0.001, 'Absolute')
                $path = [Drawing.Drawing2D.GraphicsPath]::new()
                $figure = $geo.Figures[0]
                $points = @($figure.StartPoint) + @($figure.Segments[0].Points)
                $path.AddPolygon([Drawing.PointF[]]($points | ForEach-Object { [Drawing.PointF]::new($_.X,$_.Y) }))
                $paint = $part.Brush ?? $part.Pen.Brush
                $pen = $null
                if ($paint -is [Windows.Media.LinearGradientBrush]) {
                    $a = $paint.StartPoint
                    $b = $paint.EndPoint
                    $brush = [Drawing.Drawing2D.LinearGradientBrush]::new(
                        [Drawing.PointF]::new(32*$a.X,32*$a.Y), [Drawing.PointF]::new(32*$b.X,32*$b.Y),
                        [Drawing.Color]::White,[Drawing.Color]::Black)
                    $blend = [Drawing.Drawing2D.ColorBlend]::new()
                    $blend.Colors = [Drawing.Color[]]($paint.GradientStops | ForEach-Object {
                        [Drawing.Color]::FromArgb($_.Color.R,$_.Color.G,$_.Color.B)
                    })
                    $blend.Positions = [single[]]$paint.GradientStops.Offset
                    $blend.Positions[0] = 0
                    $brush.InterpolationColors = $blend
                    $brush.WrapMode = 'TileFlipXY'
                } else {
                    $brush = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb($paint.Color.R,$paint.Color.G,$paint.Color.B))
                }
                if ($part.Pen) {
                    $pen = [Drawing.Pen]::new($brush, $part.Pen.Thickness)
                    $pen.LineJoin = 'Round'
                    $g.DrawPath($pen, $path)
                    $pen.Dispose()
                } else {
                    $g.FillPath($brush, $path)
                }
                $path.Dispose()
                $brush.Dispose()
            }
            if ($image.GetPixel(0,0).A -gt 32 -or $image.GetPixel($size/2,$size/2).A -ne 255) {
                throw "Unexpected transparency at $size px"
            }
            $image.Save($frame,[Drawing.Imaging.ImageFormat]::Png)
            $output.Position = 6 + 16 * $sizes.IndexOf($size)
            $writer.Write([byte]($size % 256))
            $writer.Write([byte]($size % 256))
            $writer.Write([uint16]0)
            $writer.Write([uint16]1)
            $writer.Write([uint16]32)
            $writer.Write([uint32]$frame.Length)
            $writer.Write([uint32]$offset)
            $output.Position = $offset
            $frame.WriteTo($output)
            $offset += $frame.Length
        } finally {
            $frame.Dispose()
            $g.Dispose()
            $image.Dispose()
        }
    }
    [IO.File]::WriteAllBytes((Join-Path $assets 'DXFDoctor.ico'), $output.ToArray())
} finally {
    $writer.Dispose()
    $output.Dispose()
}
