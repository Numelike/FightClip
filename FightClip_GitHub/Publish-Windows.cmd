@echo off
setlocal
cd /d "%~dp0"
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0Publish-Windows.ps1"
if errorlevel 1 (
  echo.
  echo Publish failed. Read the error above.
  pause
  exit /b 1
)
echo.
echo Publish completed.
pause
