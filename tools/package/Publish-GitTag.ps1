param([Parameter(Mandatory)][ValidateSet('patch','minor','major')][string]$Bump)
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '../..')
function Invoke-Git {
    $result = & git @args
    if ($LASTEXITCODE -ne 0) { throw ('Git failed: ' + $args[0]) }
    return $result
}
if (Invoke-Git status --porcelain) { throw 'Commit your changes before running make release-github.' }
$branch = Invoke-Git symbolic-ref --quiet --short HEAD
$head = Invoke-Git rev-parse HEAD
$remote = Invoke-Git remote get-url --push origin
if ($remote -notin @('https://github.com/Vali-98/tape-to-tape-online.git', 'https://github.com/Vali-98/tape-to-tape-online', 'git@github.com:Vali-98/tape-to-tape-online.git')) {
    throw 'origin must point to Vali-98/tape-to-tape-online.'
}
if (Invoke-Git ls-remote origin "refs/heads/$branch") {
    Invoke-Git fetch --no-tags origin "refs/heads/$branch" | Out-Host
    & git merge-base --is-ancestor FETCH_HEAD HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Pull the remote branch changes before releasing.' }
}
$path = Join-Path $PWD 'Directory.Build.props'
$original = [IO.File]::ReadAllBytes($path)
$text = [IO.File]::ReadAllText($path)
$match = [regex]::Match($text, '<VersionPrefix>(\d+)\.(\d+)\.(\d+)</VersionPrefix>')
if (!$match.Success) { throw 'Expected major.minor.patch VersionPrefix.' }
[long]$major = $match.Groups[1].Value
[long]$minor = $match.Groups[2].Value
[long]$patch = $match.Groups[3].Value
switch ($Bump) {
    major { $major++; $minor = 0; $patch = 0 }
    minor { $minor++; $patch = 0 }
    patch { $patch++ }
}
$version = "$major.$minor.$patch"
$tag = "v$version"
if (Invoke-Git tag --list $tag) { throw "Local tag $tag already exists." }
if (Invoke-Git ls-remote origin "refs/tags/$tag") { throw "Remote tag $tag already exists." }
$text = $text.Replace($match.Value, "<VersionPrefix>$version</VersionPrefix>")
$text = [regex]::Replace($text, '<VersionSuffix>.*?</VersionSuffix>', '<VersionSuffix></VersionSuffix>')
$committed = $false
try {
    [IO.File]::WriteAllText($path, $text, (New-Object Text.UTF8Encoding($false)))
    & (Join-Path $PSScriptRoot 'New-LocalRelease.ps1')
    if ((Invoke-Git rev-parse HEAD) -ne $head) { throw 'HEAD changed during the build.' }
    $otherChanges = @(Invoke-Git diff --name-only HEAD | Where-Object { $_ -ne 'Directory.Build.props' })
    if ($otherChanges.Count -gt 0) { throw 'Other tracked files changed during the build.' }
    Invoke-Git add -- Directory.Build.props | Out-Host
    Invoke-Git commit -m "Release $tag" | Out-Host
    $committed = $true
} catch {
    if (!$committed -and (Invoke-Git rev-parse HEAD) -eq $head) {
        [IO.File]::WriteAllBytes($path, $original)
        Invoke-Git reset --quiet -- Directory.Build.props | Out-Host
    }
    throw
}
Invoke-Git tag -a $tag -m "Release $tag" | Out-Host
try {
    Invoke-Git push --atomic origin "HEAD:refs/heads/$branch" "refs/tags/$tag:refs/tags/$tag" | Out-Host
} catch {
    Write-Warning "The release commit and $tag remain locally. Resolve the push error and push this branch and tag together; do not bump again."
    throw
}
Write-Output "Published $tag. Upload dist/T2TOnline-$version.zip manually on GitHub."
