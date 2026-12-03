.DEFAULT_GOAL := help
SHELL := powershell.exe
.SHELLFLAGS := -NoProfile -ExecutionPolicy Bypass -Command

# Keep machine paths in the invocation/environment or ignored local props.
GAME_DIR ?=
export GAME_DIR

.PHONY: help release install prepare-game copy-game
help:
	@Write-Output 'make release - Build and package the online mod into dist/.'
	@Write-Output 'make install GAME_DIR="path/to/Tape to Tape" - Build and install only the online mod.'
	@Write-Output 'make prepare-game GAME_DIR="path/to/Tape to Tape" - Copy isolated Host/Client games.'
	@Write-Output 'GAME_DIR is optional when T2T_GAME_DIR or Directory.Build.local.props is configured.'

release:
	powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/package/New-LocalRelease.ps1

install: release
	powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/package/Install-LocalRelease.ps1

prepare-game:
	powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/test-isolation/Prepare.ps1

copy-game: prepare-game
