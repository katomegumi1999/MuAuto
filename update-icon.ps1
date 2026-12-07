# MuAuto 图标一键更新与发布脚本
[CmdletBinding()]
param(
    [switch]$NoPublish
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$srcPath = Join-Path $root "logo.png"
$assetsDir = Join-Path $root "Assets"
$targetPngPath = Join-Path $assetsDir "logo.png"
$targetIcoPath = Join-Path $assetsDir "logo.ico"

if (-not (Test-Path $srcPath)) {
    Write-Error "未找到 logo.png 文件: $srcPath"
    exit 1
}

Write-Host "[1/3] 正在从 logo.png 生成多分辨率 logo.ico 与资源文件..." -ForegroundColor Cyan

Add-Type -AssemblyName System.Drawing

# 复制源图到 Assets 目录
Copy-Item -Path $srcPath -Destination $targetPngPath -Force

$srcImg = [System.Drawing.Bitmap]::FromFile($srcPath)
$sizes = @(16, 24, 32, 48, 64, 128, 256)
$pngStreams = @()

foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.DrawImage($srcImg, 0, 0, $s, $s)
    $g.Dispose()

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    $pngStreams += @{ Size = $s; Data = $ms.ToArray() }
    $ms.Dispose()
}
$srcImg.Dispose()

# 组装 Windows 标准 ICO 文件结构
$fs = [System.IO.File]::Create($targetIcoPath)
$bw = New-Object System.IO.BinaryWriter $fs

$bw.Write([uint16]0) # Reserved
$bw.Write([uint16]1) # Type 1 = Icon
$bw.Write([uint16]$pngStreams.Count) # 图像数量

$offset = 6 + (16 * $pngStreams.Count)

foreach ($entry in $pngStreams) {
    $w = if ($entry.Size -ge 256) { [byte]0 } else { [byte]$entry.Size }
    $h = if ($entry.Size -ge 256) { [byte]0 } else { [byte]$entry.Size }
    $bw.Write($w)
    $bw.Write($h)
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]32)
    $bw.Write([uint32]$entry.Data.Length)
    $bw.Write([uint32]$offset)
    $offset += $entry.Data.Length
}

foreach ($entry in $pngStreams) {
    $bw.Write($entry.Data)
}

$bw.Flush()
$bw.Dispose()
$fs.Dispose()

Write-Host " -> 已成功生成: $targetIcoPath" -ForegroundColor Green

if (-not $NoPublish) {
    Write-Host "[2/3] 检查并关闭运行中的 MuAuto 进程..." -ForegroundColor Cyan
    Get-Process MuAuto -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

    Write-Host "[3/3] 重新发布 Native AOT 单文件程序 (dotnet publish)..." -ForegroundColor Cyan
    Push-Location $root
    try {
        dotnet publish -c Release -r win-x64
        Write-Host "=== 图标更新并打包成功！新程序位于 bin\Release\net11.0-windows\win-x64\publish\MuAuto.exe ===" -ForegroundColor Green
    }
    finally {
        Pop-Location
    }
}
