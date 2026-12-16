#requires -Version 5.1
<#
.SYNOPSIS
    Verifies that every local asset referenced by docs/index.html exists.

.DESCRIPTION
    Reads docs/index.html (or -IndexPath), extracts src, href, poster and
    data-src attribute values, resolves local references relative to the
    index directory and fails if a referenced file is missing.

    Attributes are parsed from HTML opening tags only after HTML comments and
    script/style bodies are removed, so JavaScript snippets and code samples
    that merely mention src=/href= are ignored.

    Skipped values:
      - empty values
      - absolute URLs with a scheme (http:, https:, mailto:, data:,
        javascript:, tel:, ...)
      - protocol-relative URLs (//...)
      - bare fragments (#...) and query-only references
    Query strings and fragments are stripped from local paths before resolving.

.PARAMETER IndexPath
    Path to the HTML entry page. Defaults to docs/index.html next to tools/.

.EXAMPLE
    pwsh tools/verify-site-assets.ps1
#>
[CmdletBinding()]
param(
    [string] $IndexPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-TrackedAttributeValues {
    param([string] $Tag)

    $values = New-Object System.Collections.Generic.List[string]
    $tracked = @('src', 'href', 'poster', 'data-src')
    $i = 1
    $n = $Tag.Length
    while ($i -lt $n -and -not [char]::IsWhiteSpace($Tag[$i]) -and $Tag[$i] -ne '>' -and $Tag[$i] -ne '/') { $i++ }
    while ($i -lt $n) {
        while ($i -lt $n -and [char]::IsWhiteSpace($Tag[$i])) { $i++ }
        if ($i -ge $n -or $Tag[$i] -eq '>' -or $Tag[$i] -eq '/') { break }
        $nameStart = $i
        while ($i -lt $n -and -not [char]::IsWhiteSpace($Tag[$i]) -and $Tag[$i] -ne '=' -and $Tag[$i] -ne '>' -and $Tag[$i] -ne '/') { $i++ }
        $name = $Tag.Substring($nameStart, $i - $nameStart).ToLowerInvariant()
        while ($i -lt $n -and [char]::IsWhiteSpace($Tag[$i])) { $i++ }
        if ($i -lt $n -and $Tag[$i] -eq '=') {
            $i++
            while ($i -lt $n -and [char]::IsWhiteSpace($Tag[$i])) { $i++ }
            $value = ''
            if ($i -lt $n -and ($Tag[$i] -eq '"' -or $Tag[$i] -eq "'")) {
                $quote = $Tag[$i]
                $i++
                $valueStart = $i
                while ($i -lt $n -and $Tag[$i] -ne $quote) { $i++ }
                $value = $Tag.Substring($valueStart, $i - $valueStart)
                if ($i -lt $n) { $i++ }
            } elseif ($i -lt $n) {
                $valueStart = $i
                while ($i -lt $n -and -not [char]::IsWhiteSpace($Tag[$i]) -and $Tag[$i] -ne '>') { $i++ }
                $value = $Tag.Substring($valueStart, $i - $valueStart)
            }
            if ($tracked -contains $name) { $values.Add($value) }
        }
    }
    return $values
}

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if ([string]::IsNullOrWhiteSpace($IndexPath)) {
    $IndexPath = Join-Path $repoRoot (Join-Path 'docs' 'index.html')
} elseif (-not [IO.Path]::IsPathRooted($IndexPath)) {
    $IndexPath = Join-Path (Get-Location).Path $IndexPath
}
$indexPath = [IO.Path]::GetFullPath($IndexPath)
if (-not (Test-Path -LiteralPath $indexPath -PathType Leaf)) {
    throw ("site index not found: " + $indexPath)
}
$docsDir = Split-Path -Parent $indexPath
$html = Get-Content -LiteralPath $indexPath -Raw -Encoding UTF8

# Strip HTML comments and script/style bodies first; only real attributes in
# opening tags are parsed afterwards.
$html = [regex]::Replace($html, '(?is)(<script\b[^>]*>).*?(</script>)', '$1$2')
$html = [regex]::Replace($html, '(?is)(<style\b[^>]*>).*?(</style>)', '$1$2')
$html = [regex]::Replace($html, '(?s)<!--.*?-->', '')

# Opening tag: quoted values may contain '>' or apostrophes, so consume them whole.
$tagPattern = '(?s)<[A-Za-z][^>"'']*(?:(?:"[^"]*"|''[^'']*'')[^>"'']*)*>'
$refs = New-Object System.Collections.Generic.List[string]
foreach ($tag in [regex]::Matches($html, $tagPattern)) {
    foreach ($value in @(Get-TrackedAttributeValues -Tag $tag.Value)) { $refs.Add($value) }
}

$checked = 0
$skipped = 0
$missing = New-Object System.Collections.Generic.List[string]
$reportedMissing = @{}

foreach ($raw in $refs) {
    $ref = $raw.Trim()
    if ($ref -eq '') { $skipped++; continue }
    # Any URI scheme (http, https, mailto, data, javascript, tel, ...) is not a local file.
    if ($ref -match '^[A-Za-z][A-Za-z0-9+.-]*:') { $skipped++; continue }
    if ($ref.StartsWith('//')) { $skipped++; continue }
    if ($ref.StartsWith('#')) { $skipped++; continue }

    $clean = ($ref -split '[?#]', 2)[0]
    $clean = [Uri]::UnescapeDataString($clean).Trim()
    if ($clean -eq '') { $skipped++; continue }
    # A leading slash means "relative to the docs site root" (docs/).
    $clean = $clean.TrimStart('/')
    if ($clean -eq '') { $skipped++; continue }

    $target = [IO.Path]::GetFullPath((Join-Path $docsDir $clean))
    $checked++
    if (-not (Test-Path -LiteralPath $target -PathType Leaf)) {
        if (-not $reportedMissing.ContainsKey($ref)) {
            $reportedMissing[$ref] = $true
            $missing.Add($ref + " -> " + $target)
        }
    }
}

if ($missing.Count -gt 0) {
    foreach ($row in $missing) { Write-Host ("MISSING: " + $row) }
    throw ("missing " + $missing.Count + " local site asset(s) referenced by " + $indexPath)
}
if ($checked -eq 0) {
    throw ("no local references were parsed from " + $indexPath + "; the parser or the page markup changed unexpectedly")
}
Write-Host ("OK: verified " + $checked + " local site asset reference(s) in " + $indexPath + " (" + $skipped + " external, fragment or empty ref(s) skipped)")
