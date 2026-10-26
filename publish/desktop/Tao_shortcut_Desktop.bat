@echo off
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0Tao_shortcut_Desktop.ps1"
if errorlevel 1 (
  echo Kiem tra da giai nen day du thu muc co EXE truoc khi tao shortcut.
)
pause
