# Installs the newest release of this fork, or replaces the installed one. The settings in the `data` folder stay.
# Needs neither the sources nor a GitHub login, and works in Windows PowerShell too.
param(
    [string]$Destination = (Join-Path $env:USERPROFILE 'Apps\SourceGitSvn'),
    [string]$Repository = 'mphome/sourcegit'
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$exe = Join-Path $Destination 'SourceGitSvn.exe'
if (Get-Process -Name 'SourceGitSvn' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) {
    throw "$exe is running. Close it and run the script again."
}

$release = Invoke-RestMethod "https://api.github.com/repos/$Repository/releases/latest"
$asset = $release.assets | Where-Object { $_.name -like 'SourceGitSvn-*-win-x64.zip' } | Select-Object -First 1
if (-not $asset) {
    throw "The release $($release.tag_name) has no SourceGitSvn zip."
}

$zip = Join-Path ([IO.Path]::GetTempPath()) $asset.name
try {
    Invoke-WebRequest $asset.browser_download_url -OutFile $zip -UseBasicParsing
    if ($asset.digest -ne "sha256:$((Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant())") {
        throw 'The downloaded file is damaged. Run the script again.'
    }

    # With an empty `data` folder the application keeps its settings there, apart from an installed SourceGit.
    New-Item -ItemType Directory -Force (Join-Path $Destination 'data') | Out-Null
    Expand-Archive $zip $Destination -Force
}
finally {
    if (Test-Path $zip) {
        Remove-Item $zip -Force
    }
}

Write-Host "Installed $($release.tag_name): $exe"
