param([string]$GameDir = $env:GAME_DIR)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
. (Join-Path $repo 'tools\common\Resolve-T2TGameDir.ps1')
$game = (Resolve-T2TGameDir -GameDir $GameDir -RepoRoot $repo).Path
$exe = Join-Path $game 'Tape to Tape.exe'
if (Get-Process -Name 'Tape to Tape' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) {
    throw 'Close this game before installing the mod.'
}
$props = [xml](Get-Content -LiteralPath (Join-Path $repo 'Directory.Build.props') -Raw)
$prefix = @($props.Project.PropertyGroup | ForEach-Object { $_.VersionPrefix } | Where-Object { $_ })[0]
$suffix = @($props.Project.PropertyGroup | ForEach-Object { $_.VersionSuffix } | Where-Object { $_ }) | Select-Object -First 1
$version = if ($suffix) { "$prefix-$suffix" } else { "$prefix" }
$zip = Join-Path $repo ("dist\T2TOnline-$version.zip")
if (!(Test-Path -LiteralPath $zip)) { throw 'Run make release first.' }
$names = @('Plugins/T2TOnline.dll','Plugins/T2TOnline.pdb','UserLibs/T2TOnline.Core.dll','UserLibs/T2TOnline.Core.pdb','manifest.json','LICENSE.txt','THIRD-PARTY-NOTICES.txt','README.txt')
foreach ($folder in @('Plugins','UserLibs','Mods')) {
    foreach ($name in @('T2TOnline.dll','T2TOnline.Core.dll','T2TOnline.Steam.dll')) {
        if (Test-Path -LiteralPath (Join-Path $game ($folder + '\' + $name))) {
            throw 'A legacy flat mod installation exists. Remove its duplicate DLLs before installing the folder-layout build.'
        }
    }
}

# Extract only the allowlisted package into fresh staging before touching the game.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$stage = Join-Path $repo ('artifacts\install-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    $expected = $names | ForEach-Object { 'Mods/T2TOnline/' + $_ }
    if (Compare-Object ($expected | Sort-Object) (@($archive.Entries | ForEach-Object { $_.FullName.Replace('\','/') }) | Sort-Object)) {
        throw 'Unexpected package contents; installation refused.'
    }
    foreach ($entry in $archive.Entries) {
        $target = Join-Path $stage $entry.FullName
        New-Item -ItemType Directory -Force -Path (Split-Path $target -Parent) | Out-Null
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$target)
    }
} finally { $archive.Dispose() }

$mod = Join-Path $game 'Mods\T2TOnline'
$backup = Join-Path $game ('UserData\T2TOnline\install-backup-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
foreach ($name in $names) {
    $old = Join-Path $mod $name
    if (Test-Path -LiteralPath $old) {
        $saved = Join-Path $backup $name
        New-Item -ItemType Directory -Force -Path (Split-Path $saved -Parent) | Out-Null
        Copy-Item -LiteralPath $old -Destination $saved
    }
}
foreach ($name in $names) {
    $target = Join-Path $mod $name
    $source = Join-Path $stage ('Mods/T2TOnline/' + $name)
    New-Item -ItemType Directory -Force -Path (Split-Path $target -Parent) | Out-Null
    Copy-Item -LiteralPath $source -Destination $target -Force
    if ((Get-FileHash -LiteralPath $target).Hash -ne (Get-FileHash -LiteralPath $source).Hash) {
        throw 'Installed file verification failed; previous files are in UserData/T2TOnline/install-backup-*.'
    }
}
Write-Output 'Installed the online mod. Existing files were backed up under UserData/T2TOnline/install-backup-*.'
Write-Output 'Game saves, settings and test plugins were not modified.'
