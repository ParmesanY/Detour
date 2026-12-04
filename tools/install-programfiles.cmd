@echo off
if not exist "%~dp0Detour.exe" (
    echo Detour.exe not found next to this script.
    pause
    exit /b 1
)
start "" "%~dp0Detour.exe" --install-programfiles "%~dp0."
