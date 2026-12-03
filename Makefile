.DEFAULT_GOAL := help
SHELL := powershell.exe
.SHELLFLAGS := -NoProfile -ExecutionPolicy Bypass -Command

# Keep machine paths in the invocation/environment or ignored local props.
GAME_DIR ?=
export GAME_DIR

.PHONY: help release install prepare-game copy-game

ifneq ($(filter release-github,$(MAKECMDGOALS)),)
RELEASE_BUMP := $(filter patch minor major,$(MAKECMDGOALS))
ifneq ($(words $(RELEASE_BUMP)),1)
$(error Usage: make release-github patch|minor|major)
endif
ifneq ($(words $(MAKECMDGOALS)),2)
$(error Run release-github with only one version argument)
endif
.PHONY: patch minor major
patch minor major:
	@Write-Output 'Release command finished.'
endif

.PHONY: release-github
release-github:
	powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/package/Publish-GitTag.ps1 -Bump $(RELEASE_BUMP)
help:
	@Write-Output 'make release-github patch|minor|major - Bump, build, commit, push branch and version tag.'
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
