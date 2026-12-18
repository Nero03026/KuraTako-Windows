<#
.SYNOPSIS
    Builds KuraTako for Windows and publishes it as the latest GitHub Release.

.DESCRIPTION
    Run on Windows from a clean main that matches origin/main, after setting <Version> in Directory.Build.props
    and moving CHANGELOG.md's [Unreleased] entries under a "## [x.y.z] - <date>" heading.

    The script runs the tests, builds the x64 and ARM64 installers (each publishes the App first), and puts
    them into artifacts\release with SHA256SUMS.txt. It then creates the release v<Version> with gh: GitHub
    tags the current commit, and the notes are installer\release-notes-header.md followed by this version's
    CHANGELOG section. Only the installers are published, no portable zip.

    The project uses no GitHub Actions, so this is the only build of a release. Works in Windows PowerShell 5.1
    and PowerShell 7.

.PARAMETER DryRun
    Build and package only: skip the git and gh checks, and publish nothing.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File installer\Publish-Release.ps1 -DryRun
#>
[CmdletBinding()]
param([switch]$DryRun)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
$utf8 = New-Object System.Text.UTF8Encoding $false

# Native tools report failure only through their exit code, which $ErrorActionPreference does not see.
function Invoke-Native([string]$FilePath, [string[]]$ArgumentList) {
    & $FilePath @ArgumentList
    if ($LASTEXITCODE -ne 0) { throw "$FilePath $($ArgumentList -join ' ') failed (exit code $LASTEXITCODE)." }
}

function Get-NativeOutput([string]$FilePath, [string[]]$ArgumentList) {
    $output = & $FilePath @ArgumentList
    if ($LASTEXITCODE -ne 0) { throw "$FilePath $($ArgumentList -join ' ') failed (exit code $LASTEXITCODE)." }
    $output
}

$version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version |
    Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw 'Directory.Build.props has no <Version>.' }
$tag = "v$version"

# This version's CHANGELOG section, up to the next version or the link references at the end of the file.
$changelog = [IO.File]::ReadAllText((Join-Path $root 'CHANGELOG.md'), $utf8).Replace("`r`n", "`n")
$pattern = '(?ms)^## \[' + [regex]::Escape($version) + '\][^\n]*\n(.*?)(?=^## \[|^\[[^\]]+\]:|\z)'
$section = [regex]::Match($changelog, $pattern)
if (-not $section.Success) { throw "CHANGELOG.md has no [$version] section: move the [Unreleased] entries under one." }

if (-not $DryRun) {
    $branch = Get-NativeOutput git @('rev-parse', '--abbrev-ref', 'HEAD')
    if ($branch -ne 'main') { throw "Release from main (currently on $branch)." }
    if (Get-NativeOutput git @('status', '--porcelain')) { throw 'The working tree has uncommitted changes.' }
    Invoke-Native git @('fetch', '--quiet', 'origin', 'main')
    $head = Get-NativeOutput git @('rev-parse', 'HEAD')
    if ($head -ne (Get-NativeOutput git @('rev-parse', 'origin/main'))) { throw 'main does not match origin/main: pull or push first.' }
    if (Get-NativeOutput git @('ls-remote', '--tags', 'origin', "refs/tags/$tag")) { throw "Tag $tag already exists on origin." }
    Invoke-Native gh @('auth', 'status')
}

Invoke-Native dotnet @('test', '--project', 'tests/KuraTako.Core.Tests', '-c', 'Release')
foreach ($platform in 'x64', 'ARM64') {
    Invoke-Native dotnet @('build', 'installer', '-c', 'Release', "-p:Platform=$platform")
}

$out = Join-Path $root 'artifacts\release'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory $out | Out-Null
foreach ($arch in 'x64', 'arm64') {
    Copy-Item (Join-Path $root "artifacts\installer\KuraTako-$version-win-$arch-setup.exe") $out
}
# Listed before SHA256SUMS.txt exists, so it does not hash itself. LF line ends for sha256sum -c.
$sums = Get-ChildItem $out -File | Get-FileHash -Algorithm SHA256 |
    ForEach-Object { "$($_.Hash.ToLowerInvariant())  $(Split-Path $_.Path -Leaf)" }
[IO.File]::WriteAllText((Join-Path $out 'SHA256SUMS.txt'), (($sums -join "`n") + "`n"), $utf8)

$header = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'release-notes-header.md'), $utf8).Replace("`r`n", "`n")
$notesPath = Join-Path $root 'artifacts\release-notes.md'
$notes = $header.Replace('{version}', $version).TrimEnd() + "`n`n" + $section.Groups[1].Value.Trim() + "`n"
[IO.File]::WriteAllText($notesPath, $notes, $utf8)

Get-ChildItem $out -File | Format-Table Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } -AutoSize
if ($DryRun) {
    Write-Host "Dry run: nothing published. Files in $out, notes in $notesPath."
    return
}

$files = @((Get-ChildItem $out -File).FullName)
Invoke-Native gh (@('release', 'create', $tag) + $files + @(
    '--target', $head, '--latest', '--title', "KuraTako for Windows $version", '--notes-file', $notesPath))
Invoke-Native git @('fetch', '--quiet', '--tags', 'origin')
Write-Host "Published $tag."
