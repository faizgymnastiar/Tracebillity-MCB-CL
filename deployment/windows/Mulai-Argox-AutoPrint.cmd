@echo off
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -STA -File "%~dp0Argox-AutoPrint.ps1"
if errorlevel 1 (
  echo.
  echo Aplikasi cetak berhenti karena error di atas. Foto layar ini lalu kirim ke IT.
  pause
)
