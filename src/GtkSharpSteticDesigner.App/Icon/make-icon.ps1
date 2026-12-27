# Draws the icon of the program: a window with a form in it and a selected button with its handles.
# powershell -File make-icon.ps1 [-Preview file.png]
param([string]$Preview)
Add-Type -AssemblyName PresentationCore, WindowsBase
$ErrorActionPreference = 'Stop'

function New-Brush([string]$color) { New-Object Windows.Media.SolidColorBrush ([Windows.Media.ColorConverter]::ConvertFromString($color)) }

function New-Picture([int]$size) {
	$visual = New-Object Windows.Media.DrawingVisual
	$dc = $visual.RenderOpen()
	# Edges are put on whole pixels, or small sizes would be blurred
	function Px([double]$part) { [Math]::Round($part * $size) }
	function Box([string]$color, [double]$l, [double]$t, [double]$r, [double]$b, [double]$round) {
		$rect = New-Object Windows.Rect $l, $t, ($r - $l), ($b - $t)
		$dc.DrawRoundedRectangle((New-Brush $color), $null, $rect, $round, $round)
	}
	$small = $size -le 24
	$line = [Math]::Max(1, (Px 0.045))
	$l = Px 0.03; $r = $size - $l; $t = Px 0.08; $b = $size - $t
	$round = $size * 0.1
	$title = $t + [Math]::Max(3, (Px 0.18))
	Box '#1D3F72' $l $t $r $b $round
	# The page of the window, its upper corners are square
	Box '#F4F7FB' ($l + $line) $title ($r - $line) ($b - $line) ($round * 0.6)
	Box '#F4F7FB' ($l + $line) $title ($r - $line) ($title + $round) 0
	if(-not $small) {
		$dot = $size * 0.028; $y = ($t + $title) / 2
		foreach($i in 0..2) { $dc.DrawEllipse((New-Brush @('#FF9F43', '#8FB3E3', '#8FB3E3')[$i]), $null, (New-Object Windows.Point ($l + $size * (0.09 + 0.09 * $i)), $y), $dot, $dot) }
		# A label and a field
		Box '#8A9BB3' (Px 0.14) (Px 0.36) (Px 0.33) (Px 0.42) ($size * 0.015)
		Box '#C3CFDF' (Px 0.39) (Px 0.33) (Px 0.86) (Px 0.45) ($size * 0.02)
		$bl = Px 0.27; $br = Px 0.80; $bt = Px 0.57; $bb = Px 0.78
	} else {
		$bl = Px 0.25; $br = $size - $bl; $bt = Px 0.47; $bb = Px 0.76
	}
	Box '#2F7DE1' $bl $bt $br $bb ($(if($small) { 0 } else { $size * 0.03 }))
	if(-not $small) { Box '#FFFFFF' (Px 0.42) (Px 0.65) (Px 0.65) (Px 0.70) ($size * 0.015) }
	# The handles of the selection
	$half = [Math]::Max(1, (Px 0.045)); $edge = [Math]::Max(1, (Px 0.02))
	foreach($x in $bl, $br) { foreach($y in $bt, $bb) {
		Box '#E8710A' ($x - $half) ($y - $half) ($x + $half) ($y + $half) 0
		if($size -ge 32) { Box '#FFFFFF' ($x - $half + $edge) ($y - $half + $edge) ($x + $half - $edge) ($y + $half - $edge) 0 }
	} }
	$dc.Close()
	$bitmap = New-Object Windows.Media.Imaging.RenderTargetBitmap $size, $size, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
	$bitmap.Render($visual)
	$bitmap
}

function Get-Png($bitmap) {
	$encoder = New-Object Windows.Media.Imaging.PngBitmapEncoder
	$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
	$stream = New-Object IO.MemoryStream
	$encoder.Save($stream)
	, $stream.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pictures = foreach($size in $sizes) { , (Get-Png (New-Picture $size)) }
$file = New-Object IO.MemoryStream
$writer = New-Object IO.BinaryWriter $file
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for($i = 0; $i -lt $sizes.Count; $i++) {
	$side = [byte]($sizes[$i] % 256)
	$writer.Write($side); $writer.Write($side); $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]32)
	$writer.Write([uint32]$pictures[$i].Length); $writer.Write([uint32]$offset)
	$offset += $pictures[$i].Length
}
foreach($picture in $pictures) { $writer.Write([byte[]]$picture) }
[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'app.ico'), $file.ToArray())

if($Preview) {
	$visual = New-Object Windows.Media.DrawingVisual
	$dc = $visual.RenderOpen()
	$dc.DrawRectangle((New-Brush '#FFFFFF'), $null, (New-Object Windows.Rect 0, 0, 760, 150))
	$dc.DrawRectangle((New-Brush '#202020'), $null, (New-Object Windows.Rect 0, 150, 760, 150))
	foreach($top in 0, 150) {
		$left = 20
		foreach($size in 128, 64, 48, 32, 24, 16) {
			$dc.DrawImage((New-Picture $size), (New-Object Windows.Rect $left, ($top + 11), $size, $size))
			$left += $size + 20
		}
		# The small ones enlarged without smoothing
		foreach($size in 16, 24) {
			$copy = New-Object Windows.Media.Imaging.TransformedBitmap (New-Picture $size), (New-Object Windows.Media.ScaleTransform (128 / $size), (128 / $size))
			$dc.DrawImage($copy, (New-Object Windows.Rect $left, ($top + 11), 128, 128))
			$left += 134
		}
	}
	$dc.Close()
	$bitmap = New-Object Windows.Media.Imaging.RenderTargetBitmap 760, 300, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
	$bitmap.Render($visual)
	[IO.File]::WriteAllBytes($Preview, (Get-Png $bitmap))
}
