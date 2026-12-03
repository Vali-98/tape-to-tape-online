param(
    [string]$SourceGame = $env:GAME_DIR
)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
. (Join-Path $repo 'tools\common\Resolve-T2TGameDir.ps1')
# Machine-specific paths belong in the ignored Directory.Build.local.props,
# T2T_GAME_DIR environment variable, or an explicit invocation argument.
$source = (Resolve-T2TGameDir -GameDir $SourceGame -RepoRoot $repo).Path
$build = Join-Path $PSScriptRoot 'bin\Release\net6.0\T2TTestIsolation.dll'
if (!(Test-Path -LiteralPath (Join-Path $source 'MelonLoader\Il2CppAssemblies\UnityEngine.CoreModule.dll'))) {
    throw 'Source is missing generated MelonLoader interop assemblies.'
}
foreach ($role in @('Host','Client')) {
    $target = [IO.Path]::GetFullPath((Join-Path $repo ('game\' + $role)))
    if ($target -eq $source -or $target.StartsWith($source.TrimEnd('\') + '\',[StringComparison]::OrdinalIgnoreCase)) {
        throw 'The source game cannot contain or be one of the test-copy destinations.'
    }
    if ((Test-Path -LiteralPath $target) -and !(Test-Path -LiteralPath (Join-Path $target 'test-instance.marker'))) {
        throw ('Refusing to overwrite an unmarked directory: ' + $target)
    }
}
$testRoot = Join-Path $repo 'game'
if (Get-Process -Name 'Tape to Tape' -ErrorAction SilentlyContinue | Where-Object { $_.Path -like ($testRoot + '\*') }) {
    throw 'Close the isolated test games before preparing their files.'
}
& dotnet build (Join-Path $PSScriptRoot 'T2TTestIsolation.csproj') -c Release -m:1 "-p:T2TGameDir=$source"
if ($LASTEXITCODE -ne 0) { throw 'Test-isolation build failed.' }
& dotnet build (Join-Path $repo 'src\T2TOnline.Plugin\T2TOnline.Plugin.csproj') -c Release -m:1 "-p:T2TGameDir=$source"
if ($LASTEXITCODE -ne 0) { throw 'Online mod build failed.' }
$onlineBuild = Join-Path $repo 'src\T2TOnline.Plugin\bin\Release\net6.0'
foreach ($role in @('Host', 'Client')) {
    $target = [IO.Path]::GetFullPath((Join-Path $repo ('game\' + $role)))
    if (!(Test-Path -LiteralPath $target)) {
        New-Item -ItemType Directory -Path $target | Out-Null
    } elseif (!(Test-Path -LiteralPath (Join-Path $target 'test-instance.marker'))) {
        throw ('Refusing to overwrite an unmarked directory: ' + $target)
    }
    # Full independent copies. No links, no mirroring/deletion, no normal settings/saves.
    & robocopy $source $target /E /R:1 /W:1 /NFL /NDL /NJH /NJS /NP /XJ /XD (Join-Path $source 'UserData') (Join-Path $source 'MelonLoader\Logs') /XF '*.log'
    if ($LASTEXITCODE -ge 8) { throw ('Game copy failed for ' + $role) }
    foreach ($folder in @('Plugins', 'UserData\T2TOnline', 'TestData\Saves', 'TestData\T2TOnline')) {
        New-Item -ItemType Directory -Force -Path (Join-Path $target $folder) | Out-Null
    }
    Copy-Item -LiteralPath $build -Destination (Join-Path $target 'Plugins\T2TTestIsolation.dll') -Force
    foreach ($name in @('T2TOnline.dll','T2TOnline.pdb','T2TOnline.Core.dll','T2TOnline.Core.pdb')) {
        $part = if ($name.StartsWith('T2TOnline.Core')) { 'UserLibs' } else { 'Plugins' }
        $folder = Join-Path $target ('Mods\T2TOnline\' + $part)
        New-Item -ItemType Directory -Force -Path $folder | Out-Null
        Copy-Item -LiteralPath (Join-Path $onlineBuild $name) -Destination (Join-Path $folder $name) -Force
    }
    $manifestPath = Join-Path $target 'Mods\T2TOnline\manifest.json'
    $version = ((Get-Item -LiteralPath (Join-Path $onlineBuild 'T2TOnline.dll')).VersionInfo.ProductVersion -split '\+')[0]
    $manifest = [ordered]@{ name = 'T2T Online'; version_number = $version; description = 'Direct multiplayer' }
    [IO.File]::WriteAllText($manifestPath,($manifest | ConvertTo-Json),(New-Object Text.UTF8Encoding($false)))
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'test-instance.marker') -Destination $target -Force
    if ($role -eq 'Host') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'keyboard-only.marker') -Destination $target -Force
    }
    $settings = Join-Path $target 'UserData\T2TOnline\settings.cfg'
    if (!(Test-Path -LiteralPath $settings)) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot ($role + '.cfg')) -Destination $settings
    }
    Write-Output ('Prepared ' + $target)
}
exit 0
