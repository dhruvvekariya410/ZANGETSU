@echo off
rem Opens ZANGETSU. If it is already open, this brings its cockpit back.
cd /d "%~dp0"
if not exist "dist\v2\ZangetsuSpatial.exe" (echo ZANGETSU is not built yet. Run setup.ps1 first. & pause & exit /b 1)
tasklist /fi "imagename eq Zangetsu.exe" | find /i "Zangetsu.exe" >nul && "dist\app\zangetsu-cli.exe" quit >nul
start "" "dist\v2\ZangetsuSpatial.exe"
