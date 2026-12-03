param([string]$GameDir = $env:GAME_DIR)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
. (Join-Path $repo 'tools\common\Resolve-T2TGameDir.ps1')
$game = (Resolve-T2TGameDir -GameDir $GameDir -RepoRoot $repo).Path
if (!(Test-Path -LiteralPath (Join-Path $game 'MelonLoader\Il2CppAssemblies\Il2CppMainScriptsAssembly.dll'))) {
    throw 'Launch the source game with MelonLoader once to generate its interop assemblies before building.'
}

$props = [xml](Get-Content -LiteralPath (Join-Path $repo 'Directory.Build.props') -Raw)
$prefix = @($props.Project.PropertyGroup | ForEach-Object { $_.VersionPrefix } | Where-Object { $_ })[0]
$suffix = @($props.Project.PropertyGroup | ForEach-Object { $_.VersionSuffix } | Where-Object { $_ }) | Select-Object -First 1
$version = if ($suffix) { "$prefix-$suffix" } else { "$prefix" }
if ($version -notmatch '^\d+\.\d+\.\d+(?:-[a-zA-Z0-9.-]+)?$') { throw 'Invalid release version.' }

# Fresh staging on each invocation: no recursive cleanup or stale build files.
$work = Join-Path $repo ('artifacts\local-release-' + [Guid]::NewGuid().ToString('N'))
$build = Join-Path $work 'build'
$stage = Join-Path $work 'stage'
$mod = Join-Path $stage 'Mods\T2TOnline'
New-Item -ItemType Directory -Force -Path $build,(Join-Path $mod 'Plugins'),(Join-Path $mod 'UserLibs') | Out-Null
& dotnet build (Join-Path $repo 'src\T2TOnline.Plugin\T2TOnline.Plugin.csproj') -c Release -m:1 --no-incremental "-p:T2TGameDir=$game" -o $build
if ($LASTEXITCODE -ne 0) { throw 'Release build failed; no ZIP published.' }
$builtVersion = ((Get-Item -LiteralPath (Join-Path $build 'T2TOnline.dll')).VersionInfo.ProductVersion -split '\+')[0]
if ($builtVersion -ne $version) { throw 'Built version does not match the package version.' }

foreach ($name in @('T2TOnline.dll','T2TOnline.pdb','T2TOnline.Core.dll','T2TOnline.Core.pdb')) {
    $source = Join-Path $build $name
    if (!(Test-Path -LiteralPath $source)) { throw ('Missing build output: ' + $name) }
    # Refuse to publish embedded paths from this machine. Release PathMap should
    # already have replaced source paths; check both usual string encodings.
    $bytes = [IO.File]::ReadAllBytes($source)
    foreach ($encoding in @([Text.Encoding]::UTF8,[Text.Encoding]::Unicode)) {
        $text = $encoding.GetString($bytes)
        foreach ($privatePath in @($repo,$game,$env:USERPROFILE)) {
            if (!$privatePath) { continue }
            if ($text.IndexOf($privatePath,[StringComparison]::OrdinalIgnoreCase) -ge 0 -or
                $text.IndexOf($privatePath.Replace('\','/'),[StringComparison]::OrdinalIgnoreCase) -ge 0) {
                throw ('Machine-specific path found in ' + $name + '; no ZIP published.')
            }
        }
    }
    $part = if ($name.StartsWith('T2TOnline.Core')) { 'UserLibs' } else { 'Plugins' }
    Copy-Item -LiteralPath $source -Destination (Join-Path (Join-Path $mod $part) $name)
}
$utf8 = New-Object Text.UTF8Encoding($false)
$manifest = [ordered]@{ name = 'T2T Online'; version_number = $version; description = 'Direct LAN and Tailscale multiplayer for Tape to Tape.' }
[IO.File]::WriteAllText((Join-Path $mod 'manifest.json'),($manifest | ConvertTo-Json),$utf8)
Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination (Join-Path $mod 'LICENSE.txt')
Copy-Item -LiteralPath (Join-Path $repo 'THIRD_PARTY_NOTICES.md') -Destination (Join-Path $mod 'THIRD-PARTY-NOTICES.txt')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'PLAYTEST-README.txt') -Destination (Join-Path $mod 'README.txt')

Add-Type -AssemblyName System.IO.Compression.FileSystem
$temporaryZip = Join-Path $work 'release.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($stage,$temporaryZip,[IO.Compression.CompressionLevel]::Optimal,$false)
$archive = [IO.Compression.ZipFile]::OpenRead($temporaryZip)
try {
    $expected = @('Plugins/T2TOnline.dll','Plugins/T2TOnline.pdb','UserLibs/T2TOnline.Core.dll','UserLibs/T2TOnline.Core.pdb','manifest.json','LICENSE.txt','THIRD-PARTY-NOTICES.txt','README.txt') | ForEach-Object { 'Mods/T2TOnline/' + $_ }
    $actual = @($archive.Entries | ForEach-Object { $_.FullName.Replace('\','/') })
    if (Compare-Object ($expected | Sort-Object) ($actual | Sort-Object)) { throw 'Unexpected ZIP contents; no ZIP published.' }
} finally { $archive.Dispose() }
$dist = Join-Path $repo 'dist'
New-Item -ItemType Directory -Force -Path $dist | Out-Null
$zipName = "T2TOnline-$version.zip"
Copy-Item -LiteralPath $temporaryZip -Destination (Join-Path $dist $zipName) -Force
$hash = (Get-FileHash -LiteralPath (Join-Path $dist $zipName) -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText((Join-Path $dist ($zipName + '.sha256')),($hash + '  ' + $zipName + "`n"),$utf8)
Write-Output ('Ready: dist/' + $zipName)
Write-Output 'Package contains only the online mod, symbols, manifest and documents; no game files, settings, saves or test plugin.'
