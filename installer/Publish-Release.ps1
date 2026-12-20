[CmdletBinding()]
param([switch]$DryRun)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
$utf8 = New-Object System.Text.UTF8Encoding $false

function Invoke-Native([string]$FilePath, [string[]]$ArgumentList, [switch]$Capture) {
    if ($Capture) { $out = & $FilePath @ArgumentList } else { & $FilePath @ArgumentList }
    if ($LASTEXITCODE -ne 0) { throw "$FilePath $($ArgumentList -join ' ') failed (exit code $LASTEXITCODE)." }
    if ($Capture) { $out }
}

$version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw 'Directory.Build.props has no <Version>.' }
$tag = "v$version"
$changelog = [IO.File]::ReadAllText((Join-Path $root 'CHANGELOG.md'), $utf8).Replace("`r`n", "`n")
$section = [regex]::Match($changelog, '(?ms)^## \[' + [regex]::Escape($version) + '\][^\n]*\n(.*?)(?=^## \[|^\[[^\]]+\]:|\z)')
if (-not $section.Success) { throw "CHANGELOG.md has no [$version] section: move the [Unreleased] entries under one." }

if (-not $DryRun) {
    $branch = Invoke-Native git @('rev-parse', '--abbrev-ref', 'HEAD') -Capture
    if ($branch -ne 'main') { throw "Release from main (currently on $branch)." }
    if (Invoke-Native git @('status', '--porcelain') -Capture) { throw 'The working tree has uncommitted changes.' }
    Invoke-Native git @('fetch', '--quiet', 'origin', 'main')
    $head = Invoke-Native git @('rev-parse', 'HEAD') -Capture
    if ($head -ne (Invoke-Native git @('rev-parse', 'origin/main') -Capture)) { throw 'main does not match origin/main: pull or push first.' }
    if (Invoke-Native git @('ls-remote', '--tags', 'origin', "refs/tags/$tag") -Capture) { throw "Tag $tag already exists on origin." }
    Invoke-Native gh @('auth', 'status')
}

Invoke-Native dotnet @('test', '--project', 'tests/KuraTako.Core.Tests', '-c', 'Release')
foreach ($platform in 'x64', 'ARM64') { Invoke-Native dotnet @('build', 'installer', '-c', 'Release', "-p:Platform=$platform") }

$out = Join-Path $root 'artifacts\release'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory $out | Out-Null
foreach ($arch in 'x64', 'arm64') { Copy-Item (Join-Path $root "artifacts\installer\KuraTako-$version-win-$arch-setup.exe") $out }
$sums = Get-ChildItem $out -File | Get-FileHash -Algorithm SHA256 | ForEach-Object { "$($_.Hash.ToLowerInvariant())  $(Split-Path $_.Path -Leaf)" }
[IO.File]::WriteAllText((Join-Path $out 'SHA256SUMS.txt'), (($sums -join "`n") + "`n"), $utf8)

$header = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'release-notes-header.md'), $utf8).Replace("`r`n", "`n")
$notesPath = Join-Path $root 'artifacts\release-notes.md'
[IO.File]::WriteAllText($notesPath, ($header.Replace('{version}', $version).TrimEnd() + "`n`n" + $section.Groups[1].Value.Trim() + "`n"), $utf8)

Get-ChildItem $out -File | Format-Table Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } -AutoSize
if ($DryRun) { Write-Host "Dry run: nothing published. Files in $out, notes in $notesPath."; return }

Invoke-Native gh (@('release', 'create', $tag) + @((Get-ChildItem $out -File).FullName) + @('--target', $head, '--latest', '--title', "KuraTako for Windows $version", '--notes-file', $notesPath))
Invoke-Native git @('fetch', '--quiet', '--tags', 'origin')
Write-Host "Published $tag."
