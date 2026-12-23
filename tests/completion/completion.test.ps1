#!/usr/bin/env pwsh
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = Resolve-Path (Join-Path $PSScriptRoot '../..')
$work = Join-Path ([System.IO.Path]::GetTempPath()) ([System.IO.Path]::GetRandomFileName())
$repository = Join-Path $work 'repository'
New-Item -ItemType Directory -Path $repository | Out-Null

function Invoke-Git {
    git -C $repository @args
    if ($LASTEXITCODE -ne 0) { throw "git $args failed with exit code $LASTEXITCODE" }
}

$env:GIT_CONFIG_NOSYSTEM = '1'
$env:GIT_CONFIG_GLOBAL = Join-Path $work 'gitconfig'
$env:GIT_AUTHOR_NAME = 'Alice Example'
$env:GIT_AUTHOR_EMAIL = 'alice@example.com'
$env:GIT_COMMITTER_NAME = 'Alice Example'
$env:GIT_COMMITTER_EMAIL = 'alice@example.com'

try {
    Invoke-Git init --quiet --initial-branch=main
    Set-Content -Path (Join-Path $repository 'README.md') -Value 'hello'
    New-Item -ItemType Directory -Path (Join-Path $repository 'src') | Out-Null
    Set-Content -Path (Join-Path $repository 'src/app.txt') -Value 'app'
    Invoke-Git add .
    Invoke-Git commit --quiet -m 'Initial commit'
    Invoke-Git branch feature/login
    Invoke-Git tag v1.0.0
    Invoke-Git update-ref refs/remotes/origin/main HEAD

    . (Join-Path $root 'src/Burl.Host/Cli/Completion/burl.ps1')

    Push-Location $repository
    $script:failures = 0

    function Get-Candidates([string] $line) {
        $result = TabExpansion2 -inputScript $line -cursorColumn $line.Length
        @($result.CompletionMatches | ForEach-Object { $_.CompletionText -replace '^\.[\\/]', '' -replace '[\\/]$', '' })
    }

    function Test-Completion([string] $line, [string] $kind, [string[]] $expected) {
        $actual = Get-Candidates $line
        foreach ($candidate in $expected) {
            $offered = $actual -ccontains $candidate
            if ($kind -eq 'contains' -and -not $offered) {
                Write-Output "FAIL: '$line' does not offer '$candidate'. Offered: $($actual -join ' ')"
                $script:failures++
            }
            elseif ($kind -eq 'excludes' -and $offered) {
                Write-Output "FAIL: '$line' offers '$candidate'."
                $script:failures++
            }
        }
    }

    Test-Completion 'burl ' contains diff, log, show, blame, difftool, completion, README.md, src
    Test-Completion 'burl -' contains --browser, --port, --version, --help
    Test-Completion 'burl diff ' contains HEAD, main, feature/login, v1.0.0, origin/main, README.md
    Test-Completion 'burl diff f' contains feature/login
    Test-Completion 'burl diff f' excludes main
    Test-Completion 'burl diff -' contains --staged, --cached, --browser, --port
    Test-Completion 'burl diff -' excludes --version
    Test-Completion 'burl diff main ' contains README.md
    Test-Completion 'burl diff main ' excludes feature/login
    Test-Completion 'burl diff main -- ' contains README.md, src
    Test-Completion 'burl diff main -- ' excludes feature/login, --staged
    Test-Completion 'burl diff --staged -- s' contains src
    Test-Completion 'burl diff main..f' contains main..feature/login
    Test-Completion 'burl diff main...v' contains main...v1.0.0
    Test-Completion 'burl diff ^f' excludes ^feature/login
    Test-Completion 'burl log ' contains HEAD, main, feature/login, v1.0.0, origin/main, README.md, src
    Test-Completion 'burl log -' contains --browser, --port
    Test-Completion 'burl log -' excludes --staged, --version
    Test-Completion 'burl log main ' contains feature/login, README.md
    Test-Completion 'burl log main..f' contains main..feature/login
    Test-Completion 'burl log main...v' contains main...v1.0.0
    Test-Completion 'burl log ^f' contains ^feature/login
    Test-Completion 'burl log main -- ' contains README.md, src
    Test-Completion 'burl log main -- ' excludes feature/login
    Test-Completion 'burl log -' contains '-L'
    Test-Completion 'burl log -L 3,5:' contains 5:README.md, 5:src
    Test-Completion 'burl log -L 3,5:' excludes main
    Test-Completion 'burl log -L 3,5:s' contains 5:src
    Test-Completion "burl log -L '3,5:s" contains "'3,5:src'"
    Test-Completion 'burl log -L 3,5:README.md ' contains main, README.md
    Test-Completion 'burl blame ' contains README.md, src
    Test-Completion 'burl blame ' excludes main
    Test-Completion 'burl blame -' contains --browser
    Test-Completion 'burl blame -- ' contains README.md, src
    Test-Completion 'burl difftool ' contains README.md, src
    Test-Completion 'burl difftool ' excludes main
    Test-Completion 'burl difftool README.md ' contains README.md, src
    Test-Completion 'burl show ' contains HEAD, main, feature/login, v1.0.0, origin/main
    Test-Completion 'burl show ' excludes README.md
    Test-Completion 'burl show main ' excludes feature/login
    Test-Completion 'burl completion ' contains zsh, bash, powershell
    Test-Completion 'burl --port 5180 ' contains diff, README.md
    Test-Completion 'burl.exe diff ' contains main

    if ($script:failures -gt 0) {
        Write-Output "$script:failures PowerShell completion check(s) failed."
        exit 1
    }
    Write-Output 'PowerShell completion: all checks passed.'
}
finally {
    if ((Get-Location).Path -eq $repository) { Pop-Location }
    Remove-Item -Recurse -Force $work
}
