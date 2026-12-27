@echo off
setlocal
cd /d "%~dp0"

echo ==============================================
echo CaptureX Lite installer build
echo ==============================================
echo Needs the .NET 8 SDK. FFmpeg and Inno Setup are downloaded if missing.
echo.

where powershell.exe >nul 2>&1
if errorlevel 1 (
  echo ERROR: PowerShell was not found.
  pause
  exit /b 1
)

powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1"
if errorlevel 1 goto :failed

echo.
echo ==============================================
echo BUILD COMPLETED
echo %~dp0dist\CaptureX_Lite_Setup.exe
echo ==============================================
pause
exit /b 0

:failed
echo.
echo BUILD FAILED - review the error shown above.
pause
exit /b 1
