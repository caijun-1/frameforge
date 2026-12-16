# FrameForge build script: compile every source file with the .NET Framework csc.
# The shipped csc only understands C# 5, so never add /langversion:latest.

# -VersionedOutput: keep a local build next to (not on top of) the installed build.
# -Force: allow -VersionedOutput to overwrite an existing frozen deliverables\vX.Y.Z artifact.
param([switch]$VersionedOutput, [switch]$Force)

$ErrorActionPreference = "Stop"

# $PSScriptRoot 在"按文件执行"时一定有值;通过管道/表达式喂进来时为空,
# 这时退回当前目录,免得 Join-Path 拿到 $null 直接失败。
$root = $PSScriptRoot
if (-not $root) { $root = (Get-Location).Path }
$csc  = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

$out  = Join-Path $root "FrameForge.exe"

if (-not (Test-Path $csc)) { throw "csc.exe not found: $csc" }

# 版本号只以 src/Version.cs 为准。manifest 与关于页文案要跟它一致,
# 不一致就在这里失败,而不是等打完 tag 才发现界面还写着旧版本。
$verFile = Join-Path $root "src\Version.cs"
$verMatch = [regex]::Match((Get-Content $verFile -Raw -Encoding UTF8),
    'AssemblyInformationalVersion\("([0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?)"\)')
if (-not $verMatch.Success) { throw "cannot read AssemblyInformationalVersion from src/Version.cs" }
$ver = $verMatch.Groups[1].Value

# manifest 里的版本号固定四段:三段版本补一个 .0,四段版本原样比。
$asmVer = $ver
if (($ver -split '\.').Count -eq 3) { $asmVer = $ver + ".0" }

$manifest = Get-Content (Join-Path $root "app.manifest") -Raw -Encoding UTF8
if ($manifest -notmatch ('version="' + [regex]::Escape($asmVer) + '"')) {
    throw "app.manifest version mismatch: expected $asmVer"
}

# 属性页读的是 AssemblyFileVersion；它和 InformationalVersion 漂移过,
# 导致界面显示 1.7.0、资源管理器里还是 1.6.5。这里一并卡住。
$verRaw = Get-Content $verFile -Raw -Encoding UTF8
foreach ($attr in @("AssemblyVersion", "AssemblyFileVersion")) {
    if ($verRaw -notmatch ($attr + '\("' + [regex]::Escape($asmVer) + '"\)')) {
        throw ("src/Version.cs " + $attr + " mismatch: expected " + $asmVer)
    }
}

$i18n = Get-Content (Join-Path $root "src\I18n.cs") -Raw -Encoding UTF8
if ([regex]::Matches($i18n, ('"set\.version"\s*,\s*"FrameForge ' + [regex]::Escape($ver) + '"')).Count -ne 2) {
    throw "src/I18n.cs set.version mismatch: expected FrameForge $ver"
}

Write-Host ("version: " + $ver)

if ($VersionedOutput) {
    $outDir = Join-Path $root ("deliverables\v" + $ver)
    $out = Join-Path $outDir "FrameForge.exe"
    # 已发布的 deliverables 是冻结产物:没有 -Force 时绝不覆盖。
    $existing = @($out, ($out + ".sha256")) | Where-Object { Test-Path -LiteralPath $_ }
    if (-not $Force -and $existing.Count -gt 0) {
        throw ("release artifacts are frozen: " + $existing[0] + " already exists; pass -Force to overwrite a published release deliberately")
    }
    [IO.Directory]::CreateDirectory($outDir) | Out-Null
}

$src = @(Get-ChildItem -Path (Join-Path $root "src") -Filter *.cs -Recurse |
         Sort-Object FullName | ForEach-Object { $_.FullName })

Write-Host ("compiling " + $src.Count + " files ...")

$cscArgs = @(
    "/nologo",
    "/target:winexe",
    "/platform:anycpu",
    "/optimize+",
    "/debug-",
    "/codepage:65001",
    ("/win32manifest:" + (Join-Path $root "app.manifest")),
    ("/win32icon:" + (Join-Path $root "app.ico")),
    ("/resource:" + (Join-Path $root "app.ico") + ",app.ico"),
    # 水墨底图与表盘小剑:嵌入 exe,运行时按窗口尺寸缩放裁切。
    ("/resource:" + (Join-Path $root "assets\ref\bg_light.png") + ",bg_light.png"),
    ("/resource:" + (Join-Path $root "assets\ref\bg_dark.png") + ",bg_dark.png"),
    ("/resource:" + (Join-Path $root "assets\ref\icon_sword.png") + ",icon_sword.png"),
    # 滤镜与叠加层预览用的游戏画面。
    ("/resource:" + (Join-Path $root "assets\ref\scene_play.png") + ",scene_play.png"),
    ("/r:System.Management.dll"),
    # RTSS 安装流程要解压 zip:csc 默认不引用这两个程序集。
    ("/r:System.IO.Compression.dll"),
    ("/r:System.IO.Compression.FileSystem.dll"),
    ("/out:" + $out)
) + $src

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "build failed with exit code $LASTEXITCODE" }

$f = Get-Item $out
Write-Host ("done: " + $f.FullName)
Write-Host ("size: " + [math]::Round($f.Length / 1KB, 1) + " KB")

# 两种模式都写小写 SHA-256 sidecar,根目录 FrameForge.exe.sha256 不会过期。
$sha = (Get-FileHash -LiteralPath $out -Algorithm SHA256).Hash.ToLowerInvariant()
$sidecar = $out + ".sha256"
[IO.File]::WriteAllText($sidecar, ($sha + "  FrameForge.exe" + [Environment]::NewLine), [Text.Encoding]::ASCII)
Write-Host ("sidecar: " + $sidecar)
Write-Host ("local SHA-256: " + $sha)
