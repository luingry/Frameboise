<#
    Rasterizes the vector brand (src/Frameboise/Theme/Brand.xaml) into:
      assets/brand/frameboise.ico         multi-size icon (small sizes use Brand.LogoSmallDrawing)
      assets/brand/png/logo-<size>.png   PNG exports
      assets/brand/png/mark-512.png      mark on transparent background
      assets/brand/catalog-tile-256.png  full-bleed tile for the host catalog
      assets/brand/installer/*.bmp       pictures of the installer, at 1x and 2x
    Run with Windows PowerShell (STA, WPF available):  powershell -File scripts/render-brand.ps1
#>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Xaml

$root = Split-Path -Parent $PSScriptRoot
$brandDir = Join-Path $root 'assets/brand'
$pngDir = Join-Path $brandDir 'png'
New-Item -ItemType Directory -Force $pngDir | Out-Null

$dict = [Windows.Markup.XamlReader]::Parse((Get-Content (Join-Path $root 'src/Frameboise/Theme/Brand.xaml') -Raw))
$logo = $dict['Brand.LogoDrawing']
$small = $dict['Brand.LogoSmallDrawing']
$mark = $dict['Brand.MarkDrawing']

function Render-Drawing($drawing, [int]$size) {
    $visual = New-Object Windows.Media.DrawingVisual
    $dc = $visual.RenderOpen()
    $dc.PushTransform((New-Object Windows.Media.ScaleTransform ($size / 256), ($size / 256)))
    $dc.DrawDrawing($drawing)
    $dc.Pop()
    $dc.Close()
    $bmp = New-Object Windows.Media.Imaging.RenderTargetBitmap $size, $size, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($visual)
    return $bmp
}

function Save-Png($bitmap, [string]$path) {
    $encoder = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.File]::Create($path)
    try { $encoder.Save($stream) } finally { $stream.Dispose() }
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256
$frames = @()
foreach ($size in $sizes) {
    $drawing = if ($size -le 32) { $small } else { $logo }
    $path = Join-Path $pngDir "logo-$size.png"
    Save-Png (Render-Drawing $drawing $size) $path
    $frames += , ([IO.File]::ReadAllBytes($path))
}
Save-Png (Render-Drawing $logo 512) (Join-Path $pngDir 'logo-512.png')
Save-Png (Render-Drawing $mark 512) (Join-Path $pngDir 'mark-512.png')
# Full-bleed 256 px tile for the SwissTechKnife catalog (catalog/icons/frameboise.png in the host repository).
Save-Png (Render-Drawing $dict['Brand.TileDrawing'] 256) (Join-Path $brandDir 'catalog-tile-256.png')

# The installer takes 24-bit bitmaps, with no transparency: the logo on the color of its badge, or on white like the page.
$installerDir = Join-Path $brandDir 'installer'
New-Item -ItemType Directory -Force $installerDir | Out-Null
function Save-Wizard($drawing, [int]$width, [int]$height, [double]$share, $background) {
    $visual = New-Object Windows.Media.DrawingVisual
    $dc = $visual.RenderOpen()
    $dc.DrawRectangle($background, $null, (New-Object Windows.Rect 0, 0, $width, $height))
    $size = $width * $share
    $dc.PushTransform((New-Object Windows.Media.TranslateTransform (($width - $size) / 2), (($height - $size) / 2)))
    $dc.PushTransform((New-Object Windows.Media.ScaleTransform ($size / 256), ($size / 256)))
    $dc.DrawDrawing($drawing)
    $dc.Close()
    $bmp = New-Object Windows.Media.Imaging.RenderTargetBitmap $width, $height, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($visual)
    $encoder = New-Object Windows.Media.Imaging.BmpBitmapEncoder
    $opaque = New-Object Windows.Media.Imaging.FormatConvertedBitmap $bmp, ([Windows.Media.PixelFormats]::Bgr24), $null, 0
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($opaque))
    $name = if ($width -lt 160) { "wizard-small-${width}x$height.bmp" } else { "wizard-${width}x$height.bmp" }
    $stream = [IO.File]::Create((Join-Path $installerDir $name))
    try { $encoder.Save($stream) } finally { $stream.Dispose() }
}
foreach ($scale in 1, 2) {
    Save-Wizard $mark (164 * $scale) (314 * $scale) 0.72 $dict['Brand.BadgeBrush']
    Save-Wizard $logo (55 * $scale) (58 * $scale) 0.9 ([Windows.Media.Brushes]::White)
}

# ICO container with PNG-compressed frames (supported since Windows Vista).
$ms = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter $ms
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $data = $frames[$i]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$data.Length); $w.Write([uint32]$offset)
    $offset += $data.Length
}
foreach ($data in $frames) { $w.Write($data) }
$w.Flush()
[IO.File]::WriteAllBytes((Join-Path $brandDir 'frameboise.ico'), $ms.ToArray())

Write-Host "Brand assets written to $brandDir" -ForegroundColor Green
