# Draw two new 1280 x 640 banner compositions using project-owned art and vector text.
param([ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?$')][string] $Version)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing
$root=Split-Path -Parent $PSScriptRoot
if (!$Version) {
    $m=[regex]::Match([IO.File]::ReadAllText((Join-Path $root 'src/Version.cs')),'AssemblyInformationalVersion\("([^"]+)"\)')
    if (!$m.Success) { throw 'No release version found' }
    $Version=$m.Groups[1].Value
}
function C([string] $s) { [Drawing.ColorTranslator]::FromHtml($s) }
function Text([Drawing.Graphics] $g,[string] $s,[string] $font,[int] $n,[bool] $bold,[string] $color,[int] $x,[int] $y) {
    $style=if($bold){[Drawing.FontStyle]::Bold}else{[Drawing.FontStyle]::Regular}
    $f=[Drawing.Font]::new($font,[single]$n,$style,[Drawing.GraphicsUnit]::Pixel)
    $b=[Drawing.SolidBrush]::new((C $color))
    try { $g.DrawString($s,$f,$b,[single]$x,[single]$y,[Drawing.StringFormat]::GenericTypographic) }
    finally { $f.Dispose(); $b.Dispose() }
}
function Box([Drawing.Graphics] $g,[string] $c,[int] $x,[int] $y,[int] $w,[int] $h) {
    $b=[Drawing.SolidBrush]::new((C $c))
    try { $g.FillRectangle($b,$x,$y,$w,$h) } finally { $b.Dispose() }
}
function Rule([Drawing.Graphics] $g,[string] $c,[int] $x,[int] $y,[int] $w){ Box $g $c $x $y $w 1 }
$bg=[Drawing.Image]::FromFile((Join-Path $root 'assets/ref/bg_dark.png'))
$icon=[Drawing.Icon]::new((Join-Path $root 'app.ico'),64,64)
try {
    foreach ($locale in @('en','zh')) {
        $zh=$locale -eq 'zh'
        $font=if($zh){'Microsoft YaHei UI'}else{'Segoe UI'}
        $bmp=[Drawing.Bitmap]::new(1280,640)
        $g=[Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode=[Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.InterpolationMode=[Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.TextRenderingHint=[Drawing.Text.TextRenderingHint]::AntiAliasGridFit
        try {
            $crop=[Drawing.Rectangle]::new(0,0,1280,640)
            $g.DrawImage($bg,$crop,0,[int]($bg.Height * 0.26),$bg.Width,[int]($bg.Height * 0.72),[Drawing.GraphicsUnit]::Pixel)
            $scrim=[Drawing.Drawing2D.LinearGradientBrush]::new($crop,[Drawing.Color]::FromArgb(195,9,11,14),[Drawing.Color]::FromArgb(35,16,16,17),0.0)
            try { $g.FillRectangle($scrim,$crop) } finally { $scrim.Dispose() }
            # Composition grid, wine-red accent, ivory text, gridded FPS panel.
            Rule $g '#64433B' 72 56 1136
            Rule $g '#61443B' 72 573 1136
            Box $g '#C46C54' 72 55 56 3
            Text $g 'W I N D O W S   /   F P S' 'Segoe UI' 15 $true '#D39378' 73 77
            Box $g '#502E29' 1085 75 123 32
            Text $g "v$Version" 'Segoe UI' 17 $true '#FFE2CC' 1104 80
            $g.DrawIcon($icon,[Drawing.Rectangle]::new(72,126,63,63))
            Text $g 'FrameForge' 'Segoe UI' 70 $true '#FDF0DC' 150 106
            $tagline=if($zh){'看清每一帧。保留控制权。'}else{'See your frames. Keep control.'}
            Text $g $tagline $font 34 $true '#E6CAB0' 74 214
            $desc=if($zh){'轻量级 Windows 游戏工具 · 单文件免安装'}else{'A lightweight, portable toolkit for Windows gaming.'}
            Text $g $desc $font 21 $false '#C0AA9E' 75 272
            $cards=if($zh){@('帧率与低帧','事务级恢复','画面与 HUD')}else{@('FPS & lows','Recovery','Colour & HUD')}
            for($i=0;$i -lt $cards.Count;$i++){
                $x=75+$i*196
                Box $g '#2F2525' $x 369 174 52
                Box $g '#B45C44' $x 369 3 52
                Text $g $cards[$i] $font 19 $true '#FAE4CE' ($x+15) 383
            }
            $caps=if($zh){'PresentMon  /  RTSS  /  硬件滤镜'}else{'PresentMon  /  RTSS  /  Hardware filters'}
            Text $g $caps $font 19 $false '#C8AEA0' 75 455
            Box $g '#110F12' 816 147 392 371
            Box $g '#493633' 815 147 393 1
            Box $g '#A35D43' 815 148 2 367
            Text $g 'F R A M E   T I M E' 'Segoe UI' 16 $true '#D79878' 842 166
            Text $g '144' 'Segoe UI' 75 $true '#FFF3E0' 836 187
            Text $g 'FPS' 'Segoe UI' 20 $true '#C2A190' 984 239
            Text $g '1% LOW' 'Segoe UI' 15 $true '#A99489' 842 290
            Text $g '112' 'Segoe UI' 26 $true '#E8BD9A' 842 313
            Text $g 'FRAME' 'Segoe UI' 15 $true '#A99489' 1032 290
            Text $g '6.9 ms' 'Segoe UI' 26 $true '#E8BD9A' 1032 313
            for($i=0;$i -lt 3;$i++){Rule $g '#3B2F31' 843 (369+$i*27) 337 }
            $samples=@(435,429,424,434,426,428,409,427,426,436,424,420,431,412,424,426,403,420,424,415,421,417,425)
            $chart=[Drawing.Pen]::new((C '#DB8564'),2.4)
            try { for($i=1;$i -lt $samples.Count;$i++){ $g.DrawLine($chart,842+($i-1)*15,$samples[$i-1],842+$i*15,$samples[$i]) } }
            finally { $chart.Dispose() }
            $mock=if($zh){'HUD 示意'}else{'HUD PREVIEW'}
            Text $g $mock $font 13 $true '#986F62' 842 478
            $footer=if($zh){'github.com/caijun-1/frameforge    /    MIT 开源'}else{'github.com/caijun-1/frameforge    /    MIT open source'}
            Text $g $footer $font 17 $false '#C59684' 73 594
            Text $g "RELEASE  $Version" 'Segoe UI' 15 $true '#CE927D' 1086 595
            $file=if($zh){'social-preview.zh-CN.png'}else{'social-preview.png'}
            $bmp.Save((Join-Path $root "docs/$file"),[Drawing.Imaging.ImageFormat]::Png)
        }
        finally { $g.Dispose(); $bmp.Dispose() }
    }
}
finally { $icon.Dispose(); $bg.Dispose() }
