@echo off
setlocal
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -STA -File "%~dp0Launch-LocalChatSwarm.ps1"
if errorlevel 1 (
  echo.
  echo LocalChat Swarm exited with an error. See the message above.
  pause
)
endlocal
