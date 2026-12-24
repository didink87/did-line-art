@echo off
if not exist "%~dp0setup\install.ps1" (
    echo Extract the whole ZIP first, then open Install.cmd from the extracted folder.
    pause
    exit /b 1
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0setup\install.ps1" %*
pause
