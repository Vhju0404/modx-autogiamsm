@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

echo === [1/3] Build ban moi nhat ===
call build.bat
if errorlevel 1 exit /b 1

echo === [2/3] Dong goi ban sach 100%% (KHONG kem data/, key, log, pdb, rms dang nhap) ===
set STAGE=release\ModX_HTeam_AutoGiamSM
set ZIP=release\ModX_HTeam_AutoGiamSM_Public.zip
if exist "%STAGE%" rmdir /s /q "%STAGE%"
if exist "%ZIP%" del /f /q "%ZIP%"
mkdir "%STAGE%"

copy /Y "AutoGiamSM.exe" "%STAGE%\" >nul
copy /Y "README.md" "%STAGE%\" >nul
copy /Y "HDSD.md" "%STAGE%\" >nul
copy /Y "HDSD.txt" "%STAGE%\" >nul
xcopy /E /I /Y /Q "game" "%STAGE%\game" >nul

REM Xoa sach moi file nhay cam / dang nhap / log / pdb truoc khi nen share
if exist "%STAGE%\data" rmdir /s /q "%STAGE%\data"
if exist "%STAGE%\game\Data\rms" (
  del /f /q "%STAGE%\game\Data\rms\acc" 2>nul
  del /f /q "%STAGE%\game\Data\rms\pass" 2>nul
  del /f /q "%STAGE%\game\Data\rms\userAo*" 2>nul
  del /f /q "%STAGE%\game\Data\rms\NRIPlink" 2>nul
  del /f /q "%STAGE%\game\Data\rms\svselect" 2>nul
  del /f /q "%STAGE%\game\Data\rms\fake" 2>nul
  del /f /q "%STAGE%\game\Data\rms\check" 2>nul
)
del /f /q "%STAGE%\game\Dragonboy_vn_v231_Data\output_log.txt" 2>nul
del /f /q "%STAGE%\game\Dragonboy_vn_v231_Data\Managed\*.pdb" 2>nul
for /r "%STAGE%" %%f in (*.log *.pdb *.key) do del /f /q "%%f" 2>nul

echo === [3/3] Nen file ZIP phat hanh ===
powershell -NoProfile -Command "Compress-Archive -Path '%STAGE%\*' -DestinationPath '%ZIP%' -Force"
if errorlevel 1 exit /b 1

echo === XONG! File share sach 100%% tai: %ZIP% ===
