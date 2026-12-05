param([Parameter(Mandatory)][string]$Source, [Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
# Windows Shell and WM_SETICON need classic small DIB entries and a 256px PNG.
# Keep the high-resolution source separate; ICO dimensions cannot exceed 256px.
$image = [Drawing.Bitmap]::new([IO.Path]::GetFullPath($Source))
$entries = [Collections.Generic.List[object]]::new()
try {
    foreach ($size in @(16,24,32,48,64,128,256)) {
        $bitmap = [Drawing.Bitmap]::new($size,$size,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        try {
            $graphics.CompositingMode = [Drawing.Drawing2D.CompositingMode]::SourceCopy
            $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $graphics.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
            $attributes = [Drawing.Imaging.ImageAttributes]::new()
            try {
                $attributes.SetWrapMode([Drawing.Drawing2D.WrapMode]::TileFlipXY)
                $graphics.DrawImage($image,[Drawing.Rectangle]::new(0,0,$size,$size),0,0,$image.Width,$image.Height,[Drawing.GraphicsUnit]::Pixel,$attributes)
            } finally { $attributes.Dispose() }
            if ($size -eq 256) {
                $png = [IO.MemoryStream]::new()
                try { $bitmap.Save($png,[Drawing.Imaging.ImageFormat]::Png); $pngEntry = $png.ToArray() }
                finally { $png.Dispose() }
            }
            $memory = [IO.MemoryStream]::new(); $writer = [IO.BinaryWriter]::new($memory)
            try {
                $maskStride = [int]([Math]::Ceiling($size / 32.0) * 4)
                $writer.Write([uint32]40); $writer.Write([int]$size); $writer.Write([int]($size * 2))
                $writer.Write([uint16]1); $writer.Write([uint16]32); $writer.Write([uint32]0)
                $writer.Write([uint32]($size * $size * 4)); for($i=0;$i -lt 4;$i++){$writer.Write([int]0)}
                $pixels = $bitmap.LockBits([Drawing.Rectangle]::new(0,0,$size,$size),[Drawing.Imaging.ImageLockMode]::ReadOnly,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
                try {
                    $row = [byte[]]::new($size * 4); $mask = [byte[]]::new($maskStride * $size)
                    for($y=$size-1;$y -ge 0;$y--){
                        [Runtime.InteropServices.Marshal]::Copy([IntPtr]::Add($pixels.Scan0,$y * $pixels.Stride),$row,0,$row.Length)
                        $writer.Write($row)
                        for($x=0;$x -lt $size;$x++){if($row[$x*4+3] -eq 0){$offset=($size-1-$y)*$maskStride+[int][Math]::Floor($x/8.0);$mask[$offset]=$mask[$offset] -bor (128 -shr ($x%8))}}
                    }
                    $writer.Write($mask)
                } finally { $bitmap.UnlockBits($pixels) }
                $entries.Add(@{size=$size;data=$memory.ToArray()})
            } finally { $writer.Dispose();$memory.Dispose() }
        } finally { $graphics.Dispose();$bitmap.Dispose() }
    }
    $entries.Add(@{size=256;data=$pngEntry})
    $output = [IO.MemoryStream]::new(); $writer = [IO.BinaryWriter]::new($output)
    try {
        $writer.Write([uint16]0);$writer.Write([uint16]1);$writer.Write([uint16]$entries.Count)
        $offset=6+16*$entries.Count
        foreach($entry in $entries){$dimension=if($entry.size -eq 256){0}else{$entry.size};$writer.Write([byte]$dimension);$writer.Write([byte]$dimension);$writer.Write([uint16]0);$writer.Write([uint16]1);$writer.Write([uint16]32);$writer.Write([uint32]$entry.data.Length);$writer.Write([uint32]$offset);$offset+=$entry.data.Length}
        foreach($entry in $entries){$writer.Write([byte[]]$entry.data)}
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($Destination)))|Out-Null
        [IO.File]::WriteAllBytes([IO.Path]::GetFullPath($Destination),$output.ToArray())
    } finally { $writer.Dispose();$output.Dispose() }
} finally { $image.Dispose() }
