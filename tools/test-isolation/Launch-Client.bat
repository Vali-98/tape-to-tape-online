@echo off
set "INSTANCE=%~dp0..\..\game\Client"
if not exist "%INSTANCE%\Plugins\T2TTestIsolation.dll" exit /b 1
if not exist "%INSTANCE%\test-instance.marker" exit /b 1
start "T2T Test Client" /D "%INSTANCE%" "%INSTANCE%\Tape to Tape.exe" -screen-fullscreen 0 -screen-width 960 -screen-height 540 -logFile "%INSTANCE%\TestData\Player.log"
