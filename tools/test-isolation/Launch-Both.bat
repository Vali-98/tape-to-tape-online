@echo off
call "%~dp0Launch-Host.bat"
timeout /t 5 /nobreak >nul
call "%~dp0Launch-Client.bat"
