@echo off
start "" /d "%TEMP%" powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall.ps1"
