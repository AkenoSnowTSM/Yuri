param(
	[Parameter(Mandatory = $true)][string]$SourcePng,
	[Parameter(Mandatory = $true)][string]$DestinationIco
)

# Converts a PNG picture into a multi-size Windows .ico (used for the .exe file icon).
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256

function Get-IconFrameBytes {
	param([System.Drawing.Bitmap]$Bitmap)

	$w = $Bitmap.Width
	$h = $Bitmap.Height

	# 256x256 frame is stored as PNG (Vista+ format), smaller frames as 32bpp DIB + AND mask.
	if ($w -ge 256) {
		$pngStream = New-Object System.IO.MemoryStream
		try {
			$Bitmap.Save($pngStream, [System.Drawing.Imaging.ImageFormat]::Png)
			return ,$pngStream.ToArray()
		} finally {
			$pngStream.Dispose()
		}
	}

	$rect = New-Object System.Drawing.Rectangle -ArgumentList 0, 0, $w, $h
	$locked = $Bitmap.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
	try {
		$stride = $locked.Stride
		$pixels = New-Object byte[] ($stride * $h)
		[System.Runtime.InteropServices.Marshal]::Copy($locked.Scan0, $pixels, 0, $pixels.Length)
	} finally {
		$Bitmap.UnlockBits($locked)
	}

	# XOR bitmap: bottom-up BGRA rows.
	$xor = New-Object byte[] ($w * $h * 4)
	for ($y = 0; $y -lt $h; $y++) {
		$sourceOffset = ($h - 1 - $y) * $stride
		[Array]::Copy($pixels, $sourceOffset, $xor, $y * $w * 4, $w * 4)
	}

	# AND mask: 1 bit per pixel, rows padded to 4 bytes, fully transparent pixels marked.
	$andStride = [int]([Math]::Ceiling($w / 8.0))
	$andStride = [int]([Math]::Ceiling($andStride / 4.0)) * 4
	$and = New-Object byte[] ($andStride * $h)
	for ($y = 0; $y -lt $h; $y++) {
		for ($x = 0; $x -lt $w; $x++) {
			if ($xor[($y * $w + $x) * 4 + 3] -eq 0) {
				$index = $y * $andStride + [int][Math]::Floor($x / 8)
				$and[$index] = [byte]($and[$index] -bor (0x80 -shr ($x % 8)))
			}
		}
	}

	$headerStream = New-Object System.IO.MemoryStream
	$headerWriter = New-Object System.IO.BinaryWriter($headerStream)
	try {
		$headerWriter.Write([int32]40)                              # biSize
		$headerWriter.Write([int32]$w)                              # biWidth
		$headerWriter.Write([int32]($h * 2))                        # biHeight (XOR + AND)
		$headerWriter.Write([int16]1)                               # biPlanes
		$headerWriter.Write([int16]32)                              # biBitCount
		$headerWriter.Write([int32]0)                               # biCompression (BI_RGB)
		$headerWriter.Write([int32]($xor.Length + $and.Length))     # biSizeImage
		$headerWriter.Write([int32]0)                               # biXPelsPerMeter
		$headerWriter.Write([int32]0)                               # biYPelsPerMeter
		$headerWriter.Write([int32]0)                               # biClrUsed
		$headerWriter.Write([int32]0)                               # biClrImportant
		$headerWriter.Flush()
		$header = $headerStream.ToArray()
	} finally {
		$headerWriter.Dispose()
		$headerStream.Dispose()
	}

	$result = New-Object byte[] ($header.Length + $xor.Length + $and.Length)
	[Array]::Copy($header, 0, $result, 0, $header.Length)
	[Array]::Copy($xor, 0, $result, $header.Length, $xor.Length)
	[Array]::Copy($and, 0, $result, $header.Length + $xor.Length, $and.Length)
	return ,$result
}

$sourcePath = (Resolve-Path -LiteralPath $SourcePng).Path
$source = [System.Drawing.Image]::FromFile($sourcePath)
$frames = New-Object System.Collections.ArrayList

try {
	foreach ($size in $sizes) {
		$bitmap = New-Object System.Drawing.Bitmap -ArgumentList $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
		try {
			$graphics = [System.Drawing.Graphics]::FromImage($bitmap)
			try {
				$graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
				$graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
				$graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
				$graphics.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
				$graphics.Clear([System.Drawing.Color]::Transparent)
				$graphics.DrawImage($source, 0, 0, $size, $size)
			} finally {
				$graphics.Dispose()
			}

			$bytes = [byte[]](Get-IconFrameBytes -Bitmap $bitmap)
			[void]$frames.Add([pscustomobject]@{ Size = $size; Bytes = $bytes })
		} finally {
			$bitmap.Dispose()
		}
	}
} finally {
	$source.Dispose()
}

$destinationDirectory = Split-Path -Parent $DestinationIco
if ($destinationDirectory -and -not (Test-Path -LiteralPath $destinationDirectory)) {
	New-Item -ItemType Directory -Path $destinationDirectory -Force | Out-Null
}

$fileStream = [System.IO.File]::Create($DestinationIco)
$writer = New-Object System.IO.BinaryWriter($fileStream)
try {
	$writer.Write([int16]0)                 # reserved
	$writer.Write([int16]1)                 # type: icon
	$writer.Write([int16]$frames.Count)     # image count

	$offset = 6 + 16 * $frames.Count
	foreach ($frame in $frames) {
		$dimension = [byte]$(if ($frame.Size -ge 256) { 0 } else { $frame.Size })
		$writer.Write($dimension)           # width (0 means 256)
		$writer.Write($dimension)           # height (0 means 256)
		$writer.Write([byte]0)              # color count
		$writer.Write([byte]0)              # reserved
		$writer.Write([int16]1)             # color planes
		$writer.Write([int16]32)            # bits per pixel
		$writer.Write([int32]$frame.Bytes.Length)
		$writer.Write([int32]$offset)
		$offset += $frame.Bytes.Length
	}

	foreach ($frame in $frames) {
		$writer.Write([byte[]]$frame.Bytes)
	}
} finally {
	$writer.Dispose()
	$fileStream.Dispose()
}
