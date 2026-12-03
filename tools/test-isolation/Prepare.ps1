param(
    [string]$SourceGame
)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
. (Join-Path $repo 'tools\common\Resolve-T2TGameDir.ps1')
# Machine-specific paths belong in the ignored Directory.Build.local.props,
# T2T_GAME_DIR environment variable, or an explicit invocation argument.
$source = (Resolve-T2TGameDir -GameDir $SourceGame -RepoRoot $repo).Path
$build = Join-Path $PSScriptRoot 'bin\Release\net6.0\T2TTestIsolation.dll'
if (!(Test-Path -LiteralPath $build)) { throw 'Build T2TTestIsolation.csproj first.' }
if (!(Test-Path -LiteralPath (Join-Path $source 'MelonLoader\Il2CppAssemblies\UnityEngine.CoreModule.dll'))) {
    throw 'Source is missing generated MelonLoader interop assemblies.'
}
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
