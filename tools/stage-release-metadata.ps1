# Stage local metadata from the exact tested executable. Never builds or publishes.
param(
    [Parameter(Mandatory = $true)][string] $Exe,
    [Parameter(Mandatory = $true)][ValidatePattern('^[0-9a-fA-F]{64}$')][string] $ExpectedSha256,
    [switch] $Write
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$exeInfo = Get-Item -LiteralPath $Exe
if ($exeInfo.Name -cne 'FrameForge.exe') { throw 'Release asset must be named FrameForge.exe' }
$hash = (Get-FileHash -LiteralPath $exeInfo.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
if ($hash -ne $ExpectedSha256.ToLowerInvariant()) { throw 'Binary is not the frozen, QA-tested artifact' }
$sidecar = Get-Content -LiteralPath ($exeInfo.FullName + '.sha256') -Raw -Encoding ASCII
if ($sidecar -notmatch ('\A\s*' + $hash + '(?:[ \t]+\*?FrameForge\.exe)?\s*\z')) { throw 'Frozen SHA sidecar is missing or mismatched' }
$utf8 = New-Object System.Text.UTF8Encoding($false)
function PathAt([string] $p) { Join-Path $root $p }
function Read([string] $p) { [IO.File]::ReadAllText((PathAt $p), $utf8) }
function WriteIf([string] $p, [string] $data) {
    if ($Write) {
        $target = PathAt $p
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        [IO.File]::WriteAllText($target, $data, $utf8)
    }
}
$versionMatch = [regex]::Match((Read 'src/Version.cs'), 'AssemblyInformationalVersion\("([0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?)"\)')
if (!$versionMatch.Success) { throw 'Cannot read the canonical version' }
$version = $versionMatch.Groups[1].Value
$assemblyVersion = if ($version.Split('.').Count -eq 3) { $version + '.0' } else { $version }
$parsed = [Reflection.AssemblyName]::GetAssemblyName($exeInfo.FullName)
if ($exeInfo.VersionInfo.ProductVersion -ne $version -or $exeInfo.VersionInfo.FileVersion -ne $assemblyVersion -or $parsed.Version.ToString() -ne $assemblyVersion) {
    throw 'Release asset metadata does not match the configured version'
}
$tag = "v$version"
foreach ($notes in @("docs/release-notes/$tag.md","docs/release-notes/$tag.en.md")) {
    if (!(Read $notes).StartsWith("# FrameForge $version")) { throw "Missing versioned release notes: $notes" }
}
foreach ($readme in @('README.md','README.en.md')) {
    $text = Read $readme
    if (!$text.Contains("### $tag") -or !$text.Contains("source-$version-orange") -or !$text.Contains("alt=""FrameForge $tag""")) {
        throw "Missing top release entry or badge in $readme"
    }
}
foreach ($preview in @('docs/social-preview.png','docs/social-preview.zh-CN.png')) {
    if ((Get-Item -LiteralPath (PathAt $preview)).Length -lt 10000) { throw "Missing release preview $preview" }
}
$scoop = 'packaging/scoop/frameforge.json'
$previous = (ConvertFrom-Json (Read $scoop)).version
if ($previous -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?$') { throw 'Unexpected existing package version' }

$website = 'docs/index.html'
$site = Read $website
$site = [regex]::Replace($site, '(?i)(\bv|\bWINDOWS · )\d+\.\d+\.\d+(?:\.\d+)?', ('${1}' + $version))
$site = [regex]::Replace($site, '(<span id="shaText">)[0-9a-fA-F]{64}(</span>)', ('${1}' + $hash + '${2}'))
if (!$site.Contains("id=""shaText"">$hash</span>")) { throw 'Website SHA anchor is missing' }
WriteIf $website $site

$nuspec = 'packaging/chocolatey/frameforge.nuspec'
$install = 'packaging/chocolatey/tools/chocolateyInstall.ps1'
$verification = 'packaging/chocolatey/tools/VERIFICATION.txt'
foreach ($p in @($nuspec,$install,$verification,$scoop)) {
    $text = (Read $p).Replace($previous,$version)
    if ($p -eq $install) { $text = [regex]::Replace($text,"(?im)^(  checksum\s*=\s*')[0-9a-f]{64}(')",('${1}'+$hash.ToUpperInvariant()+'${2}')) }
    if ($p -eq $verification) {
        $text = [regex]::Replace($text,'(?im)^(SHA256:\s+)[0-9a-f]{64}',('${1}'+$hash.ToUpperInvariant()))
        $kb = [int][Math]::Round($exeInfo.Length / 1KB)
        $text = [regex]::Replace($text, '(?m)^(File size:\s+)\d+ bytes \(\d+ KB\)', ('${1}' + $exeInfo.Length + " bytes ($kb KB)"))
    }
    if ($p -eq $scoop) { $text = [regex]::Replace($text, '(?im)^(\s*"hash": ")[0-9a-f]{64}(")', ('${1}'+$hash+'${2}')) }
    WriteIf $p $text
}

$winget = 'packaging/winget/manifests/j/JunCai/FrameForge'
$manifestNames = @('JunCai.FrameForge.yaml','JunCai.FrameForge.installer.yaml','JunCai.FrameForge.locale.zh-CN.yaml')
foreach ($name in $manifestNames) {
    $text = (Read "$winget/$previous/$name").Replace($previous,$version)
    if ($name.EndsWith('.installer.yaml')) {
        $text = [regex]::Replace($text,'(?im)^(\s+InstallerSha256:\s+)[0-9a-f]{64}',('${1}' + $hash.ToUpperInvariant()))
    }
    WriteIf "$winget/$version/$name" $text
}
if ($Write) {
    $target = "releases/download/$tag/FrameForge.exe"
    foreach ($p in @($website,$install,$verification,$scoop,"$winget/$version/JunCai.FrameForge.installer.yaml")) {
        if (!(Read $p).ToLowerInvariant().Contains($hash)) { throw "Missing final SHA-256 in $p" }
        if ($p -ne $website -and !(Read $p).Contains($target)) { throw "Missing exact download tag in $p" }
    }
}
[pscustomobject]@{ Tag=$tag; SHA256=$hash; Bytes=$exeInfo.Length; Exe=$exeInfo.FullName; MetadataWritten=[bool]$Write }
