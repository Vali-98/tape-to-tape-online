<#
.SYNOPSIS
    Compatibility entry point for the direct-connection release packager.
.DESCRIPTION
    Uses the same implementation as make release. Emits dist/T2TOnline-<version>.zip
    with a top-level T2TOnline folder. No platform networking or test plugins ship.
#>
param([string]$GameDir = $env:GAME_DIR)
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'New-LocalRelease.ps1') -GameDir $GameDir
