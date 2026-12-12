[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$ScenarioPath,

    [Parameter(Mandatory)]
    [string]$OutputPath
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$scenarioFile = (Resolve-Path -LiteralPath $ScenarioPath).Path
$scenario = Get-Content -LiteralPath $scenarioFile -Raw | ConvertFrom-Json
if ($scenario.width -le 0 -or $scenario.height -le 0) {
    throw 'The fixture width and height must be positive.'
}
if ($null -eq $scenario.lines -or $scenario.lines.Count -eq 0) {
    throw 'The fixture scenario must contain at least one text line.'
}

$fontFamily = [string]$scenario.fontFamily
$fontSize = [single]$scenario.fontSize
$rubyFontSize = [single]$scenario.rubyFontSize
if ([string]::IsNullOrWhiteSpace($fontFamily) -or $fontSize -le 0 -or $rubyFontSize -le 0) {
    throw 'The fixture scenario must define a font family and positive font sizes.'
}

$font = [System.Drawing.Font]::new(
    $fontFamily, $fontSize, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
$rubyFont = [System.Drawing.Font]::new(
    $fontFamily, $rubyFontSize, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
$format = [System.Drawing.StringFormat]::new([System.Drawing.StringFormat]::GenericTypographic)
$bitmap = [System.Drawing.Bitmap]::new(
    [int]$scenario.width, [int]$scenario.height, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$graphics = [System.Drawing.Graphics]::FromImage($bitmap)

try {
    $graphics.Clear([System.Drawing.ColorTranslator]::FromHtml([string]$scenario.backgroundColor))
    $graphics.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
    $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $graphics.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality

    for ($lineIndex = 0; $lineIndex -lt $scenario.lines.Count; $lineIndex++) {
        $line = $scenario.lines[$lineIndex]
        $text = [string]$line.text
        if ([string]::IsNullOrWhiteSpace($text)) {
            throw "Text line $lineIndex is empty."
        }

        $x = if ($null -ne $line.x) { [single]$line.x } else { [single]$scenario.left }
        $y = if ($null -ne $line.y) {
            [single]$line.y
        }
        else {
            [single]$scenario.top + $lineIndex * [single]$scenario.lineSpacing
        }
        $lineTextColor = if ([string]::IsNullOrWhiteSpace([string]$line.textColor)) {
            [string]$scenario.textColor
        }
        else {
            [string]$line.textColor
        }
        $lineBrush = [System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml($lineTextColor))
        try {
            $graphics.DrawString($text, $font, $lineBrush, $x, $y, $format)

            foreach ($ruby in $line.ruby) {
                $base = [string]$ruby.base
                $reading = [string]$ruby.reading
                if ([string]::IsNullOrEmpty($base) -or [string]::IsNullOrEmpty($reading)) {
                    throw "Every ruby entry on text line $lineIndex must define base and reading text."
                }

                $occurrence = if ($null -ne $ruby.occurrence) { [int]$ruby.occurrence } else { 0 }
                if ($occurrence -lt 0) {
                    throw 'Ruby occurrence must be zero or greater.'
                }
                $baseIndex = -1
                $searchFrom = 0
                for ($matchIndex = 0; $matchIndex -le $occurrence; $matchIndex++) {
                    $baseIndex = $text.IndexOf($base, $searchFrom, [System.StringComparison]::Ordinal)
                    if ($baseIndex -lt 0) {
                        throw "Ruby base '$base' occurrence $occurrence was not found on text line $lineIndex."
                    }
                    $searchFrom = $baseIndex + $base.Length
                }

                $prefix = $text.Substring(0, $baseIndex)
                $prefixWidth = if ($prefix.Length -eq 0) {
                    [single]0
                }
                else {
                    $graphics.MeasureString($prefix, $font, [int]::MaxValue, $format).Width
                }
                $baseWidth = $graphics.MeasureString($base, $font, [int]::MaxValue, $format).Width
                $readingWidth = $graphics.MeasureString($reading, $rubyFont, [int]::MaxValue, $format).Width
                $rubyXOffset = if ($null -ne $ruby.xOffset) { [single]$ruby.xOffset } else { [single]0 }
                $rubyGap = if ($null -ne $ruby.gap) { [single]$ruby.gap } else { [single]2 }
                $rubyX = $x + $prefixWidth + (($baseWidth - $readingWidth) / 2) + $rubyXOffset
                $rubyY = $y - $rubyFont.Height - $rubyGap
                $graphics.DrawString($reading, $rubyFont, $lineBrush, $rubyX, $rubyY, $format)
            }
        }
        finally {
            $lineBrush.Dispose()
        }
    }

    $fullOutputPath = [System.IO.Path]::GetFullPath($OutputPath, (Get-Location).Path)
    $outputDirectory = [System.IO.Path]::GetDirectoryName($fullOutputPath)
    [System.IO.Directory]::CreateDirectory($outputDirectory) | Out-Null
    $bitmap.Save($fullOutputPath, [System.Drawing.Imaging.ImageFormat]::Png)
    Write-Output "Created $fullOutputPath ($($bitmap.Width)x$($bitmap.Height))."
}
finally {
    $graphics.Dispose()
    $bitmap.Dispose()
    $format.Dispose()
    $rubyFont.Dispose()
    $font.Dispose()
}
