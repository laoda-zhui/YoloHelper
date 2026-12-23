@echo off
setlocal
powershell.exe -NoLogo -NoProfile -STA -File "%~dp0Open-SiteStats.ps1"
if errorlevel 1 pause
