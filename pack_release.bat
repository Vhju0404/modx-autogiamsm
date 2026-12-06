@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

echo === [1/3] Dong goi ban sach v2.5.0 (KHONG kem data/, key, log, pdb) ===
set STAGE=release\ModX_HTeam_AutoGiamSM_v250
set ZIP=release\ModX_HTeam_AutoGiamSM_v250_Public.zip
if exist "%STAGE%" rmdir /s /q "%STAGE%"
if exist "%ZIP%" del /f /q "%ZIP%"
mkdir "%STAGE%"

copy /Y "AutoGiamSM.exe" "%STAGE%\" >nul
copy /Y "README.md" "%STAGE%\" >nul
copy /Y "HDSD.md" "%STAGE%\" >nul
copy /Y "HDSD.txt" "%STAGE%\" >nul
xcopy /E /I /Y /Q "game" "%STAGE%\game" >nul

if exist "%STAGE%\data" rmdir /s /q "%STAGE%\data"
for /r "%STAGE%" %%f in (*.log *.pdb *.key) do del /f /q "%%f" 2>nul

echo === [2/3] Nen file ZIP phat hanh ===
powershell -NoProfile -Command "Compress-Archive -Path '%STAGE%\*' -DestinationPath '%ZIP%' -Force"
if errorlevel 1 exit /b 1

echo === [3/3] XONG! File share sach 100%% tai: %ZIP% ===
