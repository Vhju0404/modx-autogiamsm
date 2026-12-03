@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

set GO_BIN=%USERPROFILE%\sdk\go1.20.14\bin\go.exe
if not exist "%GO_BIN%" set GO_BIN=go

echo === [1/4] Build Client Mod C# (Assembly-CSharp.dll) ===
for /f "usebackq tokens=*" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -requires Microsoft.Component.MSBuild -find MSBuild\**\Bin\MSBuild.exe`) do set MSBUILD=%%i
if not defined MSBUILD (
  echo [LOI] Khong tim thay MSBuild cua Visual Studio!
  exit /b 1
)
"%MSBUILD%" "client\AssemblyCSharp\AssemblyCSharp.csproj" /restore /p:Configuration=Release /t:Rebuild /v:minimal /clp:ErrorsOnly
if errorlevel 1 exit /b 1
if exist "client\AssemblyCSharp\bin\Release\net35\Assembly-CSharp.dll" (
  copy /Y "client\AssemblyCSharp\bin\Release\net35\Assembly-CSharp.dll" "game\Dragonboy_vn_v231_Data\Managed\Assembly-CSharp.dll" >nul
)

echo === [2/4] Nhung Icon va Manifest (go-winres) ===
set WINRES_BIN=%USERPROFILE%\go\bin\go-winres.exe
if exist "%WINRES_BIN%" (
  "%WINRES_BIN%" make --in winres\winres.json --arch amd64
  if errorlevel 1 exit /b 1
) else (
  where go-winres >nul 2>nul
  if not errorlevel 1 (
    go-winres make --in winres\winres.json --arch amd64
    if errorlevel 1 exit /b 1
  ) else (
    echo [Canh bao] Khong tim thay go-winres — giu nguyen file .syso hien co.
  )
)

echo === [3/4] Build AutoGiamSM.exe (%GO_BIN%) ===
"%GO_BIN%" build -trimpath -ldflags="-H windowsgui -s -w" -o AutoGiamSM.exe .
if errorlevel 1 exit /b 1

echo === [4/4] Chay Unit Test Golang (%GO_BIN%) ===
"%GO_BIN%" test -count=1 ./...
if errorlevel 1 exit /b 1

echo === HOAN TAT! Mo AutoGiamSM.exe de su dung (Web UI: http://127.0.0.1:20312) ===
