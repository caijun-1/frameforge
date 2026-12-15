# Push one approved local release commit via REST, refusing divergent history.
param(
    [string]$Repo = "caijun-1/frameforge",
    [ValidatePattern('^[A-Za-z0-9._-]+$')][string]$Branch = "main",
    [string]$Root = (Get-Location).Path
)
$ErrorActionPreference = "Stop"
Set-Location -LiteralPath $Root
. (Join-Path $PSScriptRoot 'github-auth.ps1')
$H = Get-FrameForgeGitHubHeaders $Repo
$api = "https://api.github.com/repos/$Repo"
function Api([string]$method,[string]$uri,$data=$null) {
    if ($null -eq $data) { return Invoke-RestMethod -Method $method -Uri $uri -Headers $H -TimeoutSec 120 }
    $json = $data | ConvertTo-Json -Depth 10 -Compress
    Invoke-RestMethod -Method $method -Uri $uri -Headers $H -Body ([Text.Encoding]::UTF8.GetBytes($json)) -ContentType 'application/json; charset=utf-8' -TimeoutSec 180
}
$local = (git rev-parse HEAD).Trim()
$localTree = (git rev-parse 'HEAD^{tree}').Trim()
$parent = (git rev-parse HEAD~1).Trim()
$parentTree = (git rev-parse 'HEAD~1^{tree}').Trim()
$remote = (Api Get "$api/git/ref/heads/$Branch").object.sha
$remoteTree = (Api Get "$api/git/commits/$remote").tree.sha
if ($remoteTree -eq $localTree) {
    [pscustomobject]@{ Commit=$remote; Tree=$remoteTree; AlreadyPushed=$true }
    return
}
if ($remoteTree -ne $parentTree) { throw 'Remote head is not the approved parent tree; no history was rewritten.' }

# Read blob bytes verbatim, including PNG, UTF-8, and Windows line endings.
function Read-BlobBase64([string]$sha) {
    if ($sha -notmatch '^[0-9a-f]{40}$') { throw "Invalid blob SHA: $sha" }
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = 'git'
    $psi.Arguments = "cat-file blob $sha"
    $psi.RedirectStandardOutput = $true
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $p = [Diagnostics.Process]::Start($psi)
    $ms = New-Object IO.MemoryStream
    try {
        $p.StandardOutput.BaseStream.CopyTo($ms)
        $p.WaitForExit()
        if ($p.ExitCode -ne 0) { throw "Unable to read local blob $sha" }
        return [Convert]::ToBase64String($ms.ToArray())
    }
    finally { $ms.Dispose(); $p.Dispose() }
}

$entries = @()
foreach ($change in @(git -c core.quotepath=false diff --no-renames --name-status $parent $local)) {
    $pieces = $change.Split([char]9)
    if ($pieces.Length -ne 2) { throw "Unexpected Git diff format: $change" }
    $path=$pieces[1]
    if ($pieces[0] -eq 'D') {
        $entries += @{path=$path; mode='100644'; type='blob'; sha=$null}
        continue
    }
    $line = git -c core.quotepath=false ls-tree HEAD -- $path
    if ($line -notmatch '^([0-9]+) blob ([0-9a-f]{40})\t') { throw "Unexpected Git tree entry: $path" }
    $mode = $Matches[1]; $sha = $Matches[2]
    $blob = Api Post "$api/git/blobs" @{ content=(Read-BlobBase64 $sha); encoding='base64' }
    if ($blob.sha -ne $sha) { throw "GitHub did not preserve blob bytes: $path" }
    $entries += @{ path=$path; mode=$mode; type='blob'; sha=$sha }
}
$tree = Api Post "$api/git/trees" @{base_tree=$remoteTree; tree=$entries}
if ($tree.sha -ne $localTree) { throw 'Candidate remote tree does not exactly match the approved local tree.' }

$commit = Api Post "$api/git/commits" @{
    tree = $localTree
    parents = @($remote)
    message = ((git log -1 --format=%B) -join [char]10).TrimEnd()
    author = @{name=(git log -1 --format=%an).Trim(); email=(git log -1 --format=%ae).Trim(); date=(git log -1 --format=%aI).Trim()}
    committer = @{name=(git log -1 --format=%cn).Trim(); email=(git log -1 --format=%ce).Trim(); date=(git log -1 --format=%cI).Trim()}
}
if ($commit.tree.sha -ne $localTree) { throw 'Commit tree was not preserved.' }
$now = (Api Get "$api/git/ref/heads/$Branch").object.sha
if ($now -ne $remote) { throw 'Remote branch changed during staging; new head left untouched.' }
[void](Api Patch "$api/git/refs/heads/$Branch" @{sha=$commit.sha; force=$false})
$final = (Api Get "$api/git/ref/heads/$Branch").object.sha
if ($final -ne $commit.sha) { throw 'After the update, the remote branch is not at the verified commit.' }
[pscustomobject]@{ Commit=$commit.sha; Tree=$localTree; AlreadyPushed=$false }
