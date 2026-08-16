# 编译 DSH 控制器（.NET Framework 4.x，使用系统自带 csc.exe，无需安装 SDK）
# 产物: DshController.exe（单文件完整版：配置内嵌、首次运行自动生成，可直接分发）
#       dshctl.exe（命令行版，可选）

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot

$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw '未找到 csc.exe（需要 .NET Framework 4.x）' }

# ---------- 生成程序图标（app.ico: 深蓝圆底 + 白色电源符号） ----------
$icoPath = "$here\app.ico"
try {
    Add-Type -AssemblyName System.Drawing
    $size = 256
    $bmp = New-Object System.Drawing.Bitmap($size, $size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $bg = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 30, 58, 138))
    $g.FillEllipse($bg, 10, 10, 236, 236)

    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White, 22)
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    # 电源符号：缺口在顶部的圆弧 + 顶部竖线
    $g.DrawArc($pen, 62, 62, 132, 132, 45, 270)
    $bar = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    $g.FillRectangle($bar, 117, 30, 22, 92)

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $png = $ms.ToArray()

    $fs = [System.IO.File]::Create($icoPath)
    $w = New-Object System.IO.BinaryWriter($fs)
    $w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]1)          # ICONDIR
    $w.Write([Byte]0); $w.Write([Byte]0)                                    # 256x256
    $w.Write([Byte]0); $w.Write([Byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$png.Length); $w.Write([UInt32]22)
    $w.Write($png)
    $w.Close(); $fs.Close()
    $g.Dispose(); $bmp.Dispose(); $pen.Dispose(); $bg.Dispose(); $bar.Dispose(); $ms.Dispose()
    Write-Host "==> 图标已生成: $icoPath"
} catch {
    Write-Host "警告: 图标生成失败（$($_.Exception.Message)），继续使用默认图标"
    $icoPath = $null
}

# ---------- 编译 ----------
$refs = @(
    '/reference:System.dll',
    '/reference:System.Core.dll',
    '/reference:System.Drawing.dll',
    '/reference:System.Windows.Forms.dll',
    '/reference:System.Web.Extensions.dll'
)
$common = @('/nologo', '/optimize+', '/codepage:65001') + $refs
if ($icoPath) { $common += @("/win32icon:$icoPath") }

Write-Host '==> 编译 DshController.exe (单文件完整版) ...'
& $csc @common /target:winexe /out:"$here\DshController.exe" /win32manifest:"$here\app.manifest" "$here\Program.cs"
if ($LASTEXITCODE -ne 0) { throw '编译 DshController.exe 失败' }

Write-Host '==> 编译 dshctl.exe (命令行) ...'
& $csc @common /target:exe /out:"$here\dshctl.exe" "$here\Program.cs"
if ($LASTEXITCODE -ne 0) { throw '编译 dshctl.exe 失败' }

Write-Host '完成:'
Get-ChildItem "$here\DshController.exe", "$here\dshctl.exe" | Select-Object Name, Length, LastWriteTime | Format-Table -AutoSize
