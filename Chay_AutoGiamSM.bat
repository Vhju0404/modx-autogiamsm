@echo off
setlocal
cd /d "%~dp0"

if not exist "%~dp0AutoGiamSM.exe" (
    echo [LOI] Chua co file AutoGiamSM.exe. Hay chay build.bat truoc.
    exit /b 1
)

start "" "%~dp0AutoGiamSM.exe"
exit /b 0
