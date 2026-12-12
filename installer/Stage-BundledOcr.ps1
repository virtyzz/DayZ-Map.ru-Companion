[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$ApplicationDirectory,
    [string]$SevenZipPath = "$env:ProgramFiles\7-Zip\7z.exe"
)

$ErrorActionPreference = 'Stop'
$assets = Join-Path $PSScriptRoot 'third_party'
$installerName = 'tesseract-ocr-w64-setup-5.5.3.20260724.exe'
$hashes = @{
    $installerName    = 'BEE9E3434BD94FD65387D9BE28CD467A41F61B1275383B55B0F59A1331270AE4'
    'eng.traineddata' = '7D4322BD2A7749724879683FC3912CB542F19906C83BCC1A52132556427170B2'
    'rus.traineddata' = 'E16E5E036CCE1D9EC2B00063CF8B54472625B9E14D893A169E2B0DEDEB4DF225'
}
foreach ($asset in $hashes.GetEnumerator()) {
    $path = Join-Path $assets $asset.Key
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $asset.Value) {
        throw "Unexpected SHA-256 for $path"
    }
}

if (-not (Test-Path -LiteralPath $SevenZipPath -PathType Leaf)) {
    throw 'Install full 7-Zip or pass -SevenZipPath to 7z.exe.'
}
$sevenZip = (Resolve-Path -LiteralPath $SevenZipPath).ProviderPath
$applicationDirectory = (Resolve-Path -LiteralPath $ApplicationDirectory).ProviderPath
$destination = Join-Path $applicationDirectory 'ocr'
$staging = Join-Path $applicationDirectory ('.ocr-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $staging | Out-Null

try {
    $installer = Join-Path $assets $installerName
    & $sevenZip x -tNsis -y "-o$staging" $installer 'tesseract.exe' '*.dll' 'doc\*'
    if ($LASTEXITCODE -ne 0) { throw 'Tesseract OCR extraction failed.' }
    Copy-Item -LiteralPath (Join-Path $assets 'THIRD-PARTY-NOTICES.md') -Destination (Join-Path $staging 'doc')

    $languageDirectory = Join-Path $staging 'tessdata'
    New-Item -ItemType Directory -Path $languageDirectory | Out-Null
    foreach ($language in @('eng', 'rus')) {
        Copy-Item -LiteralPath (Join-Path $assets "$language.traineddata") -Destination $languageDirectory
    }

    $executable = Join-Path $staging 'tesseract.exe'
    $originalPath = $env:Path
    try {
        # Check that OCR can run with only packaged DLLs and Windows system libraries.
        $env:Path = Join-Path $env:SystemRoot 'System32'
        $version = & $executable --version
        if ($LASTEXITCODE -ne 0 -or $version[0] -ne 'tesseract v5.5.3.20260724') {
            throw "Unexpected bundled Tesseract version: $version"
        }
        $languages = & $executable --tessdata-dir $languageDirectory --list-langs
        if ($LASTEXITCODE -ne 0 -or $languages -notcontains 'eng' -or $languages -notcontains 'rus') {
            throw "Bundled Tesseract language validation failed: $languages"
        }

        Add-Type -AssemblyName System.Drawing
        $testImage = Join-Path $staging 'smoke-test.png'
        $bitmap = [Drawing.Bitmap]::new(380, 100)
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        $font = [Drawing.Font]::new('Arial', 36)
        try {
            $graphics.Clear([Drawing.Color]::White)
            $graphics.DrawString('12345 67890', $font, [Drawing.Brushes]::Black, 12, 12)
            $bitmap.Save($testImage, [Drawing.Imaging.ImageFormat]::Png)
        } finally {
            $font.Dispose()
            $graphics.Dispose()
            $bitmap.Dispose()
        }
        $recognized = & $executable $testImage stdout --tessdata-dir $languageDirectory -l rus+eng --psm 7 --dpi 192
        if ($LASTEXITCODE -ne 0 -or ($recognized -join ' ').Trim() -ne '12345 67890') {
            throw "Bundled Tesseract recognition test failed: $recognized"
        }
        Remove-Item -LiteralPath $testImage
    } finally {
        $env:Path = $originalPath
    }

    if (Test-Path -LiteralPath $destination) {
        if ((Get-Item -LiteralPath $destination -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "OCR destination must be a regular directory: $destination"
        }
        Remove-Item -LiteralPath $destination -Recurse -Force
    }
    Move-Item -LiteralPath $staging -Destination $destination
    Write-Host 'Bundled Tesseract OCR 5.5.3 verified with rus+eng.'
} finally {
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
}
