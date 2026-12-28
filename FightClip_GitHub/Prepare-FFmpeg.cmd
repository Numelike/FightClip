@echo off
setlocal
cd /d "%~dp0"
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0Prepare-FFmpeg.ps1"
if errorlevel 1 (
  echo.
  echo FFmpeg setup failed. Read the error above.
  pause
  exit /b 1
)
echo.
echo FFmpeg setup completed.
pause
