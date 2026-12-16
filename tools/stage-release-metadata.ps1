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
# Validate the complete candidate set before touching the website or any manifest.
# In particular, Scoop supplies the previous directory name for the WinGet templates.
$pending = [ordered]@{}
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
# Only rewrite the explicit current-version slots below. Historical version mentions in
# prose, screenshots and release notes must never be touched by a global version regex.
function Set-SiteVersion([string] $html, [string] $pattern, [string] $label, [int] $expected) {
    $rx = [regex]::new($pattern, [Text.RegularExpressions.RegexOptions]::IgnoreCase)
    $hits = $rx.Matches($html).Count
    if ($hits -ne $expected) { throw "Website version slot '$label' matched $hits time(s), expected $expected" }
    $rx.Replace($html, ('${1}' + $version))
}
$site = Set-SiteVersion $site '(WINDOWS \u00b7 )\d+\.\d+\.\d+(?:\.\d+)?' 'brand' 1
$site = Set-SiteVersion $site '(WINDOWS NATIVE \u00b7 V)\d+\.\d+\.\d+(?:\.\d+)?' 'kicker' 1
$site = Set-SiteVersion $site '(data-i18n="nav_dl">[^<]*?v)\d+\.\d+\.\d+(?:\.\d+)?' 'nav download button' 2
$site = Set-SiteVersion $site '(nav_dl: "[^"]*?v)\d+\.\d+\.\d+(?:\.\d+)?' 'nav download i18n' 2
$site = Set-SiteVersion $site '(data-i18n="cta_dl">[^<]*?v)\d+\.\d+\.\d+(?:\.\d+)?' 'cta download button' 2
$site = Set-SiteVersion $site '(cta_dl: "[^"]*?v)\d+\.\d+\.\d+(?:\.\d+)?' 'cta download i18n' 2
$site = Set-SiteVersion $site '(data-i18n="ver_p">[^<]*?v)\d+\.\d+\.\d+(?:\.\d+)?' 'verify blurb' 1
$site = Set-SiteVersion $site '(ver_p: "[^"]*?v)\d+\.\d+\.\d+(?:\.\d+)?' 'verify blurb i18n' 2
$site = Set-SiteVersion $site '(# v)\d+\.\d+\.\d+(?:\.\d+)?(?= FrameForge\.exe SHA-256)' 'sha heading' 1
$site = Set-SiteVersion $site '(FrameForge v)\d+\.\d+\.\d+(?:\.\d+)?(?= \u00b7 MIT License)' 'footer' 1
$site = [regex]::Replace($site, '(<span id="shaText">)[0-9a-fA-F]{64}(</span>)', ('${1}' + $hash + '${2}'))
if (!$site.Contains("id=""shaText"">$hash</span>")) { throw 'Website SHA anchor is missing' }
$pending[$website] = $site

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
    $pending[$p] = $text
}

$winget = 'packaging/winget/manifests/j/JunCai/FrameForge'
$schemaVersion = '1.28.0'
$privacy = 'PrivacyUrl: https://github.com/caijun-1/frameforge#数据与隐私'
if (!(Read 'README.md').Contains('## 数据与隐私')) { throw 'WinGet privacy link has no matching README heading' }
$manifestNames = @('JunCai.FrameForge.yaml','JunCai.FrameForge.installer.yaml','JunCai.FrameForge.locale.zh-CN.yaml')
foreach ($name in $manifestNames) {
    $text = Read "$winget/$previous/$name"
    $text = $text.Replace("PackageVersion: $previous","PackageVersion: $version").Replace("/v$previous","/v$version")
    $kind = if ($name.EndsWith('.installer.yaml')) { 'installer' } elseif ($name.EndsWith('.locale.zh-CN.yaml')) { 'defaultLocale' } else { 'version' }
    $schema = '# yaml-language-server: $schema=https://aka.ms/winget-manifest.' + $kind + '.' + $schemaVersion + '.schema.json'
    $text = [regex]::Replace($text, '(?m)^# yaml-language-server: .*?(?=\r?$)', [Text.RegularExpressions.MatchEvaluator]{ param($m) $schema })
    $text = [regex]::Replace($text, '(?m)^ManifestVersion: [\d.]+(?=\r?$)', "ManifestVersion: $schemaVersion")
    if (!$text.StartsWith($schema) -or !$text.Contains("ManifestVersion: $schemaVersion") -or
        !$text.Contains("ManifestType: $kind") -or !$text.Contains("PackageVersion: $version")) {
        throw "Unexpected WinGet template: $name"
    }
    if ($kind -eq 'defaultLocale') {
        $text = [regex]::Replace($text, '(?m)^PrivacyUrl: [^\r\n]*\r?\n', '')
        $text = [regex]::Replace($text, '(?m)^LicenseUrl: ', ($privacy + [Environment]::NewLine + 'LicenseUrl: '))
        if (!$text.Contains($privacy) -or !$text.Contains("releases/tag/$tag")) { throw "Invalid WinGet locale: $name" }
    }
    if ($name.EndsWith('.installer.yaml')) {
        $text = [regex]::Replace($text,'(?im)^(\s+InstallerSha256:\s+)[0-9a-f]{64}',('${1}' + $hash.ToUpperInvariant()))
    }
    $pending["$winget/$version/$name"] = $text
}
$target = "releases/download/$tag/FrameForge.exe"
foreach ($p in @($website,$install,$verification,$scoop,"$winget/$version/JunCai.FrameForge.installer.yaml")) {
    if (!$pending[$p].ToLowerInvariant().Contains($hash)) { throw "Missing final SHA-256 in $p" }
    if ($p -ne $website -and !$pending[$p].Contains($target)) { throw "Missing exact download tag in $p" }
}
$scoopData = ConvertFrom-Json $pending[$scoop]
if ($scoopData.version -ne $version -or $scoopData.architecture.'64bit'.hash -ne $hash -or
    ([xml]$pending[$nuspec]).package.metadata.version -ne $version) { throw 'Inconsistent package versions or checksums' }
if ($Write) {
    foreach ($p in $pending.Keys) {
        $file = PathAt $p
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file))
        [IO.File]::WriteAllText($file, $pending[$p], $utf8)
    }
}
[pscustomobject]@{ Tag=$tag; SHA256=$hash; Bytes=$exeInfo.Length; Exe=$exeInfo.FullName; MetadataWritten=[bool]$Write }
