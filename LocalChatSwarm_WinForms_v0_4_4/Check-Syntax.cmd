@echo off
setlocal
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0Test-LocalChatSwarmSyntax.ps1"
if errorlevel 1 (
  echo.
  pause
)
endlocal
