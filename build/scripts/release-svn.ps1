# Builds this fork and puts the zip with the application into a GitHub release. Runs on this computer,
# without GitHub Actions. `install-svn.ps1` takes the newest release on another computer.
#
# Needs `gh` with a login. Only a pushed commit of the branch `svn` is released.
param(
    [string]$Repository = 'mphome/sourcegit',
    # Only the owner of the repository sees a draft.
    [switch]$Draft
)

$ErrorActionPreference = 'Stop'

function Invoke-Checked([string]$Program, [string[]]$Arguments) {
    $result = & $Program @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Program $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
    $result
}

$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if ((Invoke-Checked git @('-C', $root, 'branch', '--show-current')) -ne 'svn') {
    throw 'Switch to the branch `svn`.'
}
if (Invoke-Checked git @('-C', $root, 'status', '--porcelain')) {
    throw 'There are changes which are not committed.'
}

Invoke-Checked git @('-C', $root, 'fetch', '--quiet', 'origin', 'svn')
$commit = Invoke-Checked git @('-C', $root, 'rev-parse', 'HEAD')
if ($commit -ne (Invoke-Checked git @('-C', $root, 'rev-parse', 'origin/svn'))) {
    throw 'The branch `svn` here and on GitHub differ. Run `git push` or `git pull` first.'
}

# This workflow of the original application would tell its Homebrew repository about our release.
if (-not $Draft) {
    $workflows = Invoke-Checked gh @('workflow', 'list', '--repo', $Repository, '--all', '--json', 'path,state') | ConvertFrom-Json
    if ($workflows | Where-Object { $_.path -like '*/homebrew-notify.yml' -and $_.state -eq 'active' }) {
        throw "Turn off the workflow first: gh workflow disable homebrew-notify.yml --repo $Repository"
    }
}

# Not `v...`: such a tag starts the release workflow of the original application.
$version = Get-Date -Format 'yyyy.MM.dd-HHmm'
$folder = Join-Path ([IO.Path]::GetTempPath()) "sourcegit-svn-release-$version"
$zip = Join-Path $folder "SourceGitSvn-$version-win-x64.zip"
try {
    & (Join-Path $PSScriptRoot 'publish-svn.ps1') -Destination (Join-Path $folder 'app')

    # Without the `data` folder: it has the settings of this computer.
    Compress-Archive -Path (Join-Path $folder 'app\*.exe'), (Join-Path $folder 'app\*.dll') -DestinationPath $zip

    $arguments = @(
        'release', 'create', "svn-$version", $zip,
        '--repo', $Repository,
        '--target', $commit,
        '--title', "SourceGitSvn $version",
        '--notes', 'Personal build of SourceGit with Subversion support. Windows x64, unpack and run `SourceGitSvn.exe`.'
    )
    if ($Draft) {
        $arguments += '--draft'
    }
    Invoke-Checked gh $arguments
}
finally {
    if (Test-Path $folder) {
        Remove-Item $folder -Recurse -Force
    }
}
