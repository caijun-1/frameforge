# Load only an existing Git Credential Manager credential, in process memory.
function Get-FrameForgeGitHubHeaders([string] $Repo) {
    if ($Repo -notmatch '^[A-Za-z0-9_-]+/[A-Za-z0-9_.-]+$') { throw 'Invalid GitHub repository name' }
    $beforePrompt = $env:GIT_TERMINAL_PROMPT
    $beforeGcm = $env:GCM_INTERACTIVE
    $env:GIT_TERMINAL_PROMPT = '0'
    $env:GCM_INTERACTIVE = 'Never'
    $lines = $line = $null
    try {
        $owner = $Repo.Split('/')[0]
        $protocol = (@('protocol=https','host=github.com',"username=$owner",'','') -join [char]10)
        $lines = $protocol | & git credential fill 2>$null
        $line = @($lines | Where-Object { $_ -like 'password=*' }) | Select-Object -First 1
        if (!$line) { throw 'No existing GitHub credential for this owner; sign in through Git Credential Manager first.' }
        @{
            Authorization = 'Bearer ' + $line.Substring(9).Trim()
            'User-Agent' = 'FrameForge-Release'
            Accept = 'application/vnd.github+json'
            'X-GitHub-Api-Version' = '2022-11-28'
        }
    }
    finally {
        $lines = $line = $null
        $env:GIT_TERMINAL_PROMPT = $beforePrompt
        $env:GCM_INTERACTIVE = $beforeGcm
    }
}
