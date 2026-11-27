param([switch]$Push)

$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$gitCommand = Get-Command git -ErrorAction SilentlyContinue
$gitExecutable = if ($gitCommand) { $gitCommand.Source } else { $null }
if (-not $gitExecutable) {
    foreach ($candidate in @('G:\Program Files\Git\cmd\git.exe', 'C:\Program Files\Git\cmd\git.exe', 'E:\workbuddy\WorkBuddyAI\resources\vendor\PortableGit\cmd\git.exe')) {
        if (Test-Path -LiteralPath $candidate) { $gitExecutable = $candidate; break }
    }
}
if (-not $gitExecutable) { throw 'Git was not found. Install Git for Windows and retry.' }

function Invoke-Git {
    & $gitExecutable -c "safe.directory=$projectRoot" -C $projectRoot @args
    if ($LASTEXITCODE -ne 0) { throw "Git failed with exit code $LASTEXITCODE" }
}

if (-not (Test-Path -LiteralPath (Join-Path $projectRoot '.git'))) { Invoke-Git init -b main }
Invoke-Git rev-parse --show-toplevel
$authorName = & $gitExecutable -c "safe.directory=$projectRoot" -C $projectRoot config --get user.name
if (-not $authorName) { Invoke-Git config --local user.name 'CScan Maintainer' }
$authorEmail = & $gitExecutable -c "safe.directory=$projectRoot" -C $projectRoot config --get user.email
if (-not $authorEmail) { Invoke-Git config --local user.email 'maintainer@cscan.local' }
$remoteUrl = 'https://github.com/moluhualuo/CScan.git'
$existingRemote = & $gitExecutable -c "safe.directory=$projectRoot" -C $projectRoot config --get remote.origin.url
if ($existingRemote) {
    if ($existingRemote.TrimEnd('/') -ne $remoteUrl) {
        throw "origin already points to $existingRemote; refusing to replace it."
    }
} else { Invoke-Git remote add origin $remoteUrl }
Invoke-Git add -- .gitignore .gitattributes README.md src docs scripts build/CScan.bat
Invoke-Git diff --cached --check
& $gitExecutable -c "safe.directory=$projectRoot" -C $projectRoot diff --cached --quiet
$stagedExit = $LASTEXITCODE
if ($stagedExit -eq 1) {
    Invoke-Git commit -m 'Initial commit: disk analysis, recycle actions and process memory scanning'
} elseif ($stagedExit -ne 0) { throw 'Unable to inspect staged changes.' }
Invoke-Git status --short
Invoke-Git log -1 --oneline
if ($Push) {
    # Never force-push: existing remote history remains protected.
    Invoke-Git push -u origin main
}
