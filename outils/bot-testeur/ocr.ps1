# OCR de Windows sur une image (étape D1a-78) : rend le texte lu, ligne par ligne, en UTF-8.
# Windows PowerShell 5.1 seulement (l'accès à Windows.Media.Ocr n'existe plus dans PowerShell 7).
# Appelé par ecran.py : powershell.exe -File ocr.ps1 -Image <png> [-Zone x,y,l,h] [-Langue fr-FR] [-Contraste 2.5]
# -Contraste > 1 : image passée en gris et contraste renforcé (texte pâle sous un voile du jeu).
param([Parameter(Mandatory = $true)][string]$Image, [string]$Zone = "", [string]$Langue = "fr-FR", [double]$Contraste = 1.0)
$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
Add-Type -AssemblyName System.Runtime.WindowsRuntime
Add-Type -AssemblyName System.Drawing
$null = [Windows.Storage.StorageFile, Windows.Storage, ContentType = WindowsRuntime]
$null = [Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType = WindowsRuntime]
$null = [Windows.Graphics.Imaging.BitmapDecoder, Windows.Graphics, ContentType = WindowsRuntime]
$null = [Windows.Globalization.Language, Windows.Globalization, ContentType = WindowsRuntime]

$asTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
        $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
function Attendre($op, [Type]$type) {
    $t = $asTask.MakeGenericMethod($type).Invoke($null, @($op))
    $t.Wait(-1) | Out-Null
    $t.Result
}

$source = $Image
if ($Zone -eq "" -and $Contraste -ne 1.0) {
    $tmp = [System.Drawing.Image]::FromFile($Image)
    $Zone = "0,0,$($tmp.Width),$($tmp.Height)"
    $tmp.Dispose()
}
if ($Zone -ne "") {
    # découpe de la zone (pixels de l'image), agrandie x2 : l'OCR lit mieux les petits textes du jeu
    $z = $Zone.Split(",") | ForEach-Object { [int]$_ }
    $img = [System.Drawing.Image]::FromFile($Image)
    $x = [Math]::Max(0, $z[0]); $y = [Math]::Max(0, $z[1])
    $l = [Math]::Min($z[2], $img.Width - $x); $h = [Math]::Min($z[3], $img.Height - $y)
    $bmp = New-Object System.Drawing.Bitmap ($l * 2), ($h * 2)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $attributs = New-Object System.Drawing.Imaging.ImageAttributes
    if ($Contraste -ne 1.0) {
        $c = [single]$Contraste; $t = [single]((1.0 - $Contraste) / 2.0)
        $gr = @([single]0.299, [single]0.587, [single]0.114)
        $m = New-Object System.Drawing.Imaging.ColorMatrix
        foreach ($ligne in 0..2) { foreach ($col in 0..2) { $m.Item($ligne, $col) = $gr[$ligne] * $c } }
        $m.Item(3, 3) = 1; $m.Item(4, 0) = $t; $m.Item(4, 1) = $t; $m.Item(4, 2) = $t; $m.Item(4, 4) = 1
        $attributs.SetColorMatrix($m)
    }
    $g.DrawImage($img, (New-Object System.Drawing.Rectangle 0, 0, ($l * 2), ($h * 2)), $x, $y, $l, $h, [System.Drawing.GraphicsUnit]::Pixel, $attributs)
    $g.Dispose(); $img.Dispose()
    # la découpe reste à côté de l'image (réécrite à chaque fois, jamais effacée)
    $source = [System.IO.Path]::ChangeExtension($Image, ".zone.png")
    $bmp.Save($source, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
}

$fichier = Attendre ([Windows.Storage.StorageFile]::GetFileFromPathAsync((Resolve-Path $source).Path)) ([Windows.Storage.StorageFile])
$flux = Attendre ($fichier.OpenAsync([Windows.Storage.FileAccessMode]::Read)) ([Windows.Storage.Streams.IRandomAccessStream])
$decodeur = Attendre ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($flux)) ([Windows.Graphics.Imaging.BitmapDecoder])
$bitmapOcr = Attendre ($decodeur.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
$moteur = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage((New-Object Windows.Globalization.Language $Langue))
if ($null -eq $moteur) { $moteur = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages() }
if ($null -eq $moteur) { exit 3 }
$resultat = Attendre ($moteur.RecognizeAsync($bitmapOcr)) ([Windows.Media.Ocr.OcrResult])
$flux.Dispose()
foreach ($ligne in $resultat.Lines) { [Console]::Out.WriteLine($ligne.Text) }
