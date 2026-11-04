# Space Separator ribbon icon.
#
# A wall junction in plan (solid poche) with the space separation line traced
# around it as a dashed contour, in the house gradient: magenta -> violet -> blue.
# Drawn in a 32-unit space and supersampled, so the 16 px version is not a blur.

Add-Type -AssemblyName System.Drawing

$OutDir = $args[0]
if (-not $OutDir) { throw "usage: make_icon.ps1 <output folder>" }

# House palette, as used by the other add-ins' artwork and the WPF accent brush.
# The poche is a mid grey rather than near-black: it reads as a wall hatch, and it
# holds up on both the light and the dark Revit ribbon. Lighter than this and the
# 16 px version loses its shape against a light ribbon.
$Magenta = [System.Drawing.Color]::FromArgb(255, 0xFF, 0x18, 0xA6)
$Violet  = [System.Drawing.Color]::FromArgb(255, 0x8A, 0x1F, 0xD0)
$Blue    = [System.Drawing.Color]::FromArgb(255, 0x2B, 0x3C, 0xE8)
$Poche   = [System.Drawing.Color]::FromArgb(255, 0x6E, 0x6E, 0x7A)

# The wall, clockwise from the top of the vertical arm. Two arms ten units
# thick meeting at a corner — a room corner as a plan reads it.
$Wall = @(
    @(  6.0,  5.0 ), @( 16.0,  5.0 ), @( 16.0, 17.0 ),
    @( 27.0, 17.0 ), @( 27.0, 27.0 ), @(  6.0, 27.0 )
)

function New-Icon {
    param(
        [int]    $Size,
        [single] $Stroke,     # dashed line width, in 32-unit space
        [single] $Gap,        # distance from the wall face to the dashed line
        [single] $Period,     # wanted dash + gap length; adjusted to close the loop
        [single] $Ratio       # dash length as a multiple of the gap between dashes
    )

    $ss = 16                         # supersampling factor
    $px = $Size * $ss
    $u  = $px / 32.0                 # one unit of the 32-unit design space

    # The separation line: the wall outline, pushed off both faces. Every
    # coordinate needs its own parentheses — PowerShell binds the comma operator
    # tighter than + and -, so "16.0 + $d, 5.0 - $d" would parse as
    # 16.0 + ($d, 5.0) - $d and fail on an array subtraction.
    $d = $Gap
    $line = @(
        @( (6.0 - $d), (5.0 - $d) ), @( (16.0 + $d), (5.0 - $d) ), @( (16.0 + $d), (17.0 - $d) ),
        @( (27.0 + $d), (17.0 - $d) ), @( (27.0 + $d), (27.0 + $d) ), @( (6.0 - $d), (27.0 + $d) )
    )

    # Fit a whole number of dashes onto the closed contour, so the loop closes on
    # a dash instead of leaving a stub where the path started.
    $perimeter = 0.0
    for ($i = 0; $i -lt $line.Count; $i++) {
        $a = $line[$i]
        $b = $line[($i + 1) % $line.Count]
        $perimeter += [Math]::Sqrt(([Math]::Pow($b[0] - $a[0], 2)) + ([Math]::Pow($b[1] - $a[1], 2)))
    }
    $count = [Math]::Max(4, [Math]::Round($perimeter / $Period))
    $fitted = $perimeter / $count
    $on  = $fitted * $Ratio / ($Ratio + 1.0) / $Stroke
    $off = $fitted / ($Ratio + 1.0) / $Stroke

    $bmp = New-Object System.Drawing.Bitmap($px, $px, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g   = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode      = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $toPoints = {
        param($pts)
        $out = New-Object 'System.Drawing.PointF[]' $pts.Count
        for ($i = 0; $i -lt $pts.Count; $i++) {
            $out[$i] = New-Object System.Drawing.PointF(($pts[$i][0] * $u), ($pts[$i][1] * $u))
        }
        ,$out
    }

    $wallPts = & $toPoints $Wall
    $linePts = & $toPoints $line

    $brush = New-Object System.Drawing.SolidBrush($Poche)
    $g.FillPolygon($brush, [System.Drawing.PointF[]]$wallPts)
    $brush.Dispose()

    # Gradient runs corner to corner, so each arm of the contour picks up a
    # different part of the sweep.
    $rect  = New-Object System.Drawing.RectangleF(0, 0, $px, $px)
    $grad  = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, $Magenta, $Blue, 45.0)
    $blend = New-Object System.Drawing.Drawing2D.ColorBlend(3)
    $blend.Colors    = @($Magenta, $Violet, $Blue)
    $blend.Positions = @(0.0, 0.55, 1.0)
    $grad.InterpolationColors = $blend

    $pen = New-Object System.Drawing.Pen($grad, ($Stroke * $u))
    $pen.DashStyle   = [System.Drawing.Drawing2D.DashStyle]::Custom
    $pen.DashPattern = [single[]]@($on, $off)
    $pen.DashCap     = [System.Drawing.Drawing2D.DashCap]::Flat
    $pen.LineJoin    = [System.Drawing.Drawing2D.LineJoin]::Miter
    $pen.MiterLimit  = 4.0
    $g.DrawPolygon($pen, [System.Drawing.PointF[]]$linePts)
    $pen.Dispose()
    $grad.Dispose()
    $g.Dispose()

    # Down to the real size in one high-quality step.
    $final = New-Object System.Drawing.Bitmap($Size, $Size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $gf = [System.Drawing.Graphics]::FromImage($final)
    $gf.InterpolationMode  = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $gf.PixelOffsetMode    = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $gf.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $gf.Clear([System.Drawing.Color]::Transparent)
    $gf.DrawImage($bmp, (New-Object System.Drawing.Rectangle(0, 0, $Size, $Size)))
    $gf.Dispose()
    $bmp.Dispose()

    # Write-Host, not Write-Output: anything written to the pipeline here would
    # be returned alongside the bitmap and the caller would get an array.
    Write-Host "  ${Size}px: $count dashes, $([Math]::Round($fitted,2)) units apart"
    ,$final
}

# The 16 px button needs fewer, fatter dashes or it turns into a dotted smudge.
$icon256 = New-Icon -Size 256 -Stroke 1.5 -Gap 2.5 -Period 5.0 -Ratio 1.5
$icon32  = New-Icon -Size 32  -Stroke 1.7 -Gap 2.5 -Period 5.3 -Ratio 1.5
$icon16  = New-Icon -Size 16  -Stroke 3.4 -Gap 3.0 -Period 9.6 -Ratio 1.2

$icon256.Save((Join-Path $OutDir 'spaceseparator_256.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$icon32.Save((Join-Path $OutDir 'spaceseparator_32.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$icon16.Save((Join-Path $OutDir 'spaceseparator_16.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$icon256.Dispose(); $icon32.Dispose(); $icon16.Dispose()

Write-Output "written to $OutDir"
