# Resize the existing Skillhold artwork using Windows' built-in System.Drawing.
# Build-time only. User installation has no PowerShell invocation requirement.
param(
    [Parameter(Mandatory = $true)][string]$Source,
    [Parameter(Mandatory = $true)][string]$Destination
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$image = [Drawing.Image]::FromFile($Source)
try {
    foreach ($asset in @(
        @{ Name = 'StoreLogo'; Size = 50 },
        @{ Name = 'Square150x150Logo'; Size = 150 },
        @{ Name = 'Square44x44Logo'; Size = 44 }
    )) {
        $bitmap = New-Object Drawing.Bitmap($asset.Size, $asset.Size)
        try {
            $graphics = [Drawing.Graphics]::FromImage($bitmap)
            try {
                $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                $graphics.DrawImage($image, 0, 0, $asset.Size, $asset.Size)
            } finally { $graphics.Dispose() }
            $bitmap.Save((Join-Path $Destination ($asset.Name + '.png')), [Drawing.Imaging.ImageFormat]::Png)
        } finally { $bitmap.Dispose() }
    }
} finally { $image.Dispose() }
