#Requires -Version 5.1
<#
    Genere src\VSCodeTabs\app.ico, l'icone de l'application.

    Le motif est volontairement minimal: un onglet actif fondu dans un panneau, plus un
    onglet inactif a cote. A 16 pixels tout detail supplementaire tourne a la bouillie.

    Toutes les tailles sont ecrites en DIB 32 bits, y compris 256. Le format ICO accepte
    des entrees PNG depuis Vista, mais la classe System.Drawing.Icon les avale mal, et
    c'est elle qui pose l'icone de la fenetre et donc celle de la barre des taches.
#>

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$output = Join-Path $root 'src\VSCodeTabs\app.ico'

function New-RoundedPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$radius, [bool]$topOnly) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = [Math]::Min([Math]::Min($radius * 2, $w), $h)
    if ($d -lt 0.5) { $d = 0.5 }

    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)

    if ($topOnly) {
        $path.AddLine($x + $w, $y + $h, $x, $y + $h)
    } else {
        $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
        $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    }

    $path.CloseFigure()
    return $path
}

function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = [float]$size
    $pad = $s * 0.045

    # Fond: carre arrondi, degrade bleu VSCode
    $back = New-RoundedPath $pad $pad ($s - 2 * $pad) ($s - 2 * $pad) ($s * 0.22) $false
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF(0, 0)),
        (New-Object System.Drawing.PointF($s, $s)),
        [System.Drawing.ColorTranslator]::FromHtml('#2E8FF0'),
        [System.Drawing.ColorTranslator]::FromHtml('#0A57B5'))
    $g.FillPath($brush, $back)
    $brush.Dispose()
    $back.Dispose()

    $white = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
    $ghost = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(125, 255, 255, 255))
    $cut = New-Object System.Drawing.SolidBrush([System.Drawing.ColorTranslator]::FromHtml('#1466C4'))

    # Deux fenetres empilees. Les metaphores a base d'onglets accoles se lisent
    # "dossier" des que la taille descend: les formes fusionnent.
    $back = New-RoundedPath ($s * 0.38) ($s * 0.18) ($s * 0.44) ($s * 0.42) ($s * 0.07) $false
    $g.FillPath($ghost, $back)
    $back.Dispose()

    $front = New-RoundedPath ($s * 0.18) ($s * 0.36) ($s * 0.46) ($s * 0.46) ($s * 0.07) $false
    $g.FillPath($white, $front)
    $front.Dispose()

    # Barre d'onglets suggeree dans la fenetre de devant: un trait horizontal et une
    # separation verticale, dessines dans la couleur du fond.
    $strip = $s * 0.49
    $thickness = [Math]::Max(1.0, $s * 0.035)
    $g.FillRectangle($cut, ($s * 0.18), $strip, ($s * 0.46), $thickness)
    $g.FillRectangle($cut, ($s * 0.36), ($s * 0.36), $thickness, ($strip - $s * 0.36))

    $cut.Dispose()

    $white.Dispose()
    $ghost.Dispose()
    $g.Dispose()
    return $bmp
}

function ConvertTo-Dib([System.Drawing.Bitmap]$bmp) {
    $w = $bmp.Width
    $h = $bmp.Height

    $rect = New-Object System.Drawing.Rectangle 0, 0, $w, $h
    $locked = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly,
        [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $stride = $locked.Stride
    $pixels = New-Object byte[] ($stride * $h)
    [System.Runtime.InteropServices.Marshal]::Copy($locked.Scan0, $pixels, 0, $pixels.Length)
    $bmp.UnlockBits($locked)

    $rowBytes = $w * 4
    $maskStride = [int][Math]::Floor(($w + 31) / 32) * 4
    $maskBytes = $maskStride * $h

    $stream = New-Object System.IO.MemoryStream

    # BITMAPINFOHEADER. La hauteur est doublee: image XOR puis masque AND.
    $stream.Write([System.BitConverter]::GetBytes([int]40), 0, 4)
    $stream.Write([System.BitConverter]::GetBytes([int]$w), 0, 4)
    $stream.Write([System.BitConverter]::GetBytes([int]($h * 2)), 0, 4)
    $stream.Write([System.BitConverter]::GetBytes([int16]1), 0, 2)
    $stream.Write([System.BitConverter]::GetBytes([int16]32), 0, 2)
    $stream.Write([System.BitConverter]::GetBytes([int]0), 0, 4)
    $stream.Write([System.BitConverter]::GetBytes([int]($rowBytes * $h + $maskBytes)), 0, 4)
    foreach ($i in 1..4) { $stream.Write([System.BitConverter]::GetBytes([int]0), 0, 4) }

    # Pixels de bas en haut, BGRA, exactement le format en memoire de Format32bppArgb
    for ($y = $h - 1; $y -ge 0; $y--) {
        $stream.Write($pixels, $y * $stride, $rowBytes)
    }

    # Masque AND: inutile en 32 bits, l'alpha fait le travail
    $stream.Write((New-Object byte[] $maskBytes), 0, $maskBytes)

    $bytes = $stream.ToArray()
    $stream.Dispose()
    return $bytes
}

$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$images = @()

foreach ($size in $sizes) {
    $bmp = New-IconBitmap $size
    $images += [pscustomobject]@{ Size = $size; Data = (ConvertTo-Dib $bmp) }
    $bmp.Dispose()
}

# Assemblage du fichier ICO
$out = New-Object System.IO.MemoryStream
$out.Write([System.BitConverter]::GetBytes([int16]0), 0, 2)              # reserve
$out.Write([System.BitConverter]::GetBytes([int16]1), 0, 2)              # type icone
$out.Write([System.BitConverter]::GetBytes([int16]$images.Count), 0, 2)

$offset = 6 + 16 * $images.Count
foreach ($image in $images) {
    $dimension = if ($image.Size -ge 256) { 0 } else { $image.Size }
    $out.WriteByte([byte]$dimension)                                     # largeur
    $out.WriteByte([byte]$dimension)                                     # hauteur
    $out.WriteByte(0)                                                    # palette
    $out.WriteByte(0)                                                    # reserve
    $out.Write([System.BitConverter]::GetBytes([int16]1), 0, 2)          # plans
    $out.Write([System.BitConverter]::GetBytes([int16]32), 0, 2)         # bits par pixel
    $out.Write([System.BitConverter]::GetBytes([int]$image.Data.Length), 0, 4)
    $out.Write([System.BitConverter]::GetBytes([int]$offset), 0, 4)
    $offset += $image.Data.Length
}

foreach ($image in $images) { $out.Write($image.Data, 0, $image.Data.Length) }

[System.IO.File]::WriteAllBytes($output, $out.ToArray())
$out.Dispose()

Write-Host "icone ecrite: $output ($((Get-Item $output).Length) octets, $($images.Count) tailles)"
