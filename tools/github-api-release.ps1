# Create a verified draft, then publish it in a separate invocation after approval.
param(
    [Parameter(Mandatory = $true)][ValidatePattern('^v[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?$')][string]$Tag,
    [string]$Name = "",
    [string]$Repo = "caijun-1/frameforge",
    [Parameter(Mandatory = $true)][ValidatePattern('^[0-9a-fA-F]{40}$')][string]$Target,
    [Parameter(Mandatory = $true)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$ExpectedSha256,
    [Parameter(Mandatory = $true)][string[]]$Notes,
    [Parameter(Mandatory = $true)][string[]]$Assets,
    [ValidatePattern('^[0-9]*$')][string]$UpdateId = "",
    [switch]$Draft,
    [switch]$PublishVerified
)
$ErrorActionPreference = "Stop"
if ($Draft.IsPresent -eq $PublishVerified.IsPresent) { throw 'Select -Draft or -PublishVerified, not both.' }
if ($PublishVerified -and !$UpdateId) { throw 'Publication requires the previously verified draft ID.' }
if (!$Name) { $Name = "FrameForge $Tag" }
if ($Notes.Count -ne 2) { throw 'Expected Chinese and English release notes.' }
$parts = @($Notes | ForEach-Object { (Get-Content -LiteralPath $_ -Raw -Encoding UTF8).TrimEnd() })
foreach ($part in $parts) {
    if (!$part.StartsWith('# FrameForge ' + $Tag.Substring(1))) { throw 'Release notes have the wrong version.' }
}
$body = $parts -join (([string][char]10) * 2 + '---' + ([string][char]10) * 2)
$items = @($Assets | ForEach-Object { Get-Item -LiteralPath $_ })
$assetFiles = @{}
$digests = @{}
foreach ($f in $items) {
    if ($assetFiles.ContainsKey($f.Name)) { throw 'Duplicate local release asset.' }
    $assetFiles[$f.Name] = $f
    $digests[$f.Name] = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
}
if ($assetFiles.Count -ne 2 -or !$assetFiles.ContainsKey('FrameForge.exe') -or !$assetFiles.ContainsKey('FrameForge.exe.sha256')) {
    throw 'Expected precisely FrameForge.exe and FrameForge.exe.sha256.'
}
$wanted = $ExpectedSha256.ToLowerInvariant()
$sidecar = Get-Content -LiteralPath $assetFiles['FrameForge.exe.sha256'].FullName -Raw -Encoding ASCII
if ($digests['FrameForge.exe'] -ne $wanted -or $sidecar -notmatch ('\A\s*' + $wanted + '(?:[ \t]+\*?FrameForge\.exe)?\s*\z')) {
    throw 'Local files no longer match the tested release SHA-256.'
}
# Fail fast: the tag must name the version embedded in the frozen executable.
# ProductVersion is AssemblyInformationalVersion, which may be 3 or 4 parts.
$productVersion = ([string]$assetFiles['FrameForge.exe'].VersionInfo.ProductVersion).Trim()
if ($productVersion -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?$' -or $Tag.Substring(1) -cne $productVersion) {
    throw "Tag $Tag does not match FrameForge.exe ProductVersion '$productVersion'."
}
. (Join-Path $PSScriptRoot 'github-auth.ps1')
$H = Get-FrameForgeGitHubHeaders $Repo
$api = "https://api.github.com/repos/$Repo"
function Api([string]$method,[string]$uri,$data=$null) {
    if ($null -eq $data) { return Invoke-RestMethod -Method $method -Uri $uri -Headers $H -TimeoutSec 120 }
    $json = $data | ConvertTo-Json -Depth 10 -Compress
    Invoke-RestMethod -Method $method -Uri $uri -Headers $H -Body ([Text.Encoding]::UTF8.GetBytes($json)) -ContentType 'application/json; charset=utf-8' -TimeoutSec 180
}
function Check-Asset($asset) {
    $name=$asset.name
    if (!$assetFiles.ContainsKey($name) -or $asset.state -ne 'uploaded' -or $asset.size -ne $assetFiles[$name].Length -or
        $asset.digest -ne ('sha256:' + $digests[$name])) {
        throw "Remote asset $name does not match the frozen file. Draft remains unpublished."
    }
}
function Check-Release($r) {
    if ($r.tag_name -ne $Tag -or $r.target_commitish -ne $Target -or !$r.draft -or $r.prerelease -or $r.body -cne $body) {
        throw 'Remote draft metadata does not match the approved tag, commit, or bilingual notes.'
    }
}
function Read-TagCommit {
    # GitHub's commits endpoint returns 422 for an unknown tag. Probe the exact
    # tag ref first; only a 404 from that endpoint means no tag exists.
    try { $ref = Api Get "$api/git/ref/tags/$Tag" }
    catch {
        if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 404) { return $null }
        throw
    }
    if ($ref.ref -cne "refs/tags/$Tag" -or $ref.object.sha -notmatch '^[0-9a-fA-F]{40}$') {
        throw 'Unexpected GitHub tag reference.'
    }
    if ($ref.object.type -ceq 'commit') { return $ref.object.sha }
    if ($ref.object.type -ceq 'tag') {
        $commit = Api Get "$api/commits/$Tag"
        if ($commit.sha -notmatch '^[0-9a-fA-F]{40}$') { throw 'Annotated tag did not resolve to a commit.' }
        return $commit.sha
    }
    throw 'GitHub tag does not reference a commit or annotated tag.'
}
# Never tag accidentally from today's main after it moves, or publish a tag
# already linked to another commit. The versioned local metadata is checked separately.
$actualTarget = (Api Get "$api/git/commits/$Target").sha
if ($actualTarget -ne $Target) { throw 'Approved release commit is not available remotely.' }
$tagCommit = Read-TagCommit
if ($tagCommit -and $tagCommit -ne $Target) { throw 'This tag already points to another commit.' }

if ($UpdateId) {
    $release = Api Get "$api/releases/$UpdateId"
} else {
    $release = Api Post "$api/releases" @{
        tag_name=$Tag; target_commitish=$Target; name=$Name; body=$body; draft=$true; prerelease=$false
    }
    Write-Host ("Draft " + $release.id)
}
Check-Release $release

if ($Draft) {
    foreach ($f in $items) {
        $existing = @($release.assets | Where-Object { $_.name -ceq $f.Name })
        if ($existing.Count -gt 1) { throw "Duplicate remote filename: $($f.Name)" }
        if ($existing.Count -eq 1) { Check-Asset $existing[0]; continue }
        # Check the exact bytes again immediately before sending.
        if ((Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant() -ne $digests[$f.Name]) {
            throw "The file changed during staging: $($f.Name)"
        }
        $upload = "https://uploads.github.com/repos/$Repo/releases/$($release.id)/assets?name=" + [Uri]::EscapeDataString($f.Name)
        $uploaded = Invoke-RestMethod -Method Post -Uri $upload -Headers $H -InFile $f.FullName -ContentType 'application/octet-stream' -TimeoutSec 900
        Check-Asset $uploaded
    }
}
$release = Api Get "$api/releases/$($release.id)"
Check-Release $release
if (@($release.assets).Count -ne $assetFiles.Count) { throw 'Draft assets are missing or include unapproved files.' }
foreach ($asset in $release.assets) { Check-Asset $asset }

if ($PublishVerified) {
    $tagCommit = Read-TagCommit
    if ($tagCommit -and $tagCommit -ne $Target) { throw 'The target tag changed after draft validation.' }
    $release = Api Patch "$api/releases/$($release.id)" @{ draft=$false; make_latest='true' }
    if ($release.draft -or $release.tag_name -ne $Tag -or (Read-TagCommit) -ne $Target) {
        throw 'GitHub publication needs manual follow-up; no retry was attempted.'
    }
    foreach ($asset in $release.assets) { Check-Asset $asset }
}
[pscustomobject]@{
    ID=$release.id; Tag=$Tag; Commit=$Target; SHA256=$wanted; Bytes=$assetFiles['FrameForge.exe'].Length
    Draft=[bool]$release.draft; Url=$release.html_url
}
