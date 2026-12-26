# Builds the Release version of this fork and installs it as a separate portable application.
#
# Only the exe file is renamed: the assembly must stay `SourceGit`, resources are addressed by this name.
# The `data` folder next to the exe keeps the settings, the cache and the single instance lock apart from
# an installed SourceGit and from the Debug build.
param(
    [string]$Destination = (Join-Path $env:USERPROFILE 'Apps\SourceGitSvn'),
    [string]$Name = 'SourceGitSvn'
)

$ErrorActionPreference = 'Stop'

$repository = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$work = Join-Path ([IO.Path]::GetTempPath()) 'sourcegit-svn-publish'
$output = Join-Path $work 'output'
$exe = Join-Path $Destination "$Name.exe"

function Assert-NotRunning {
    if (Get-Process -Name $Name -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) {
        throw "$exe is running. Close it and run the script again."
    }
}

Assert-NotRunning

# Two builds in one folder break each other. The lock is released when the process ends, too.
New-Item -ItemType Directory -Force $work | Out-Null
try {
    $lock = [IO.File]::Open((Join-Path $work 'publish.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
}
catch [IO.IOException] {
    throw 'Another build of this script is running. Wait until it ends.'
}

try {
    # The native linker is found with `vswhere`.
    $installer = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
    if (Test-Path $installer) {
        $env:PATH = "$installer;$env:PATH"
    }

    # Updates of the original application must not be offered.
    dotnet publish (Join-Path $repository 'src\SourceGit.csproj') -c Release -r win-x64 `
        -p:DisableUpdateDetection=true --artifacts-path (Join-Path $work 'artifacts') -o $output
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }

    Assert-NotRunning

    New-Item -ItemType Directory -Force $Destination | Out-Null
    Copy-Item (Join-Path $output '*.dll') $Destination -Force
    Copy-Item (Join-Path $output 'SourceGit.exe') $exe -Force

    # The first installation takes the settings of the Debug build, later ones keep their own.
    $data = Join-Path $Destination 'data'
    if (-not (Test-Path $data)) {
        New-Item -ItemType Directory $data | Out-Null
        $settings = Join-Path $repository 'src\bin\Debug\net10.0\data\preference.json'
        if (Test-Path $settings) {
            Copy-Item $settings $data
        }
    }

    Write-Host "Installed: $exe"
}
finally {
    $lock.Dispose()
}
