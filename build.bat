@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

echo === [1/4] Build Client .NET 10 Native (game\NroClient250.exe) ===
pushd client
dotnet publish src\NroClientBase.csproj -c Release -r win-x64 --self-contained true -p:PublishAot=false -p:PublishSingleFile=true -p:PublishTrimmed=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:DebugSymbols=false "-p:PathMap=%CD%=/src" -o dist -v minimal
if errorlevel 1 (popd & exit /b 1)
copy /Y "dist\NroClient250.exe" "..\game\NroClient250.exe" >nul
popd

echo === [2/4] Build Rust Multi-Session Daemon (game\nro-swarm.exe) ===
set "PATH=%USERPROFILE%\.cargo\bin;C:\Tools\mingw64\bin;%PATH%"
pushd swarm-rs
set "RUSTFLAGS=--remap-path-prefix=%USERPROFILE%=/u --remap-path-prefix=%CD%=/src"
cargo test
if errorlevel 1 (popd & exit /b 1)
cargo build --release
if errorlevel 1 (popd & exit /b 1)
copy /Y "target\release\nro-swarm.exe" "..\game\nro-swarm.exe" >nul
popd

echo === [3/4] Build Go QLTK (AutoGiamSM.exe) ===
go test -count=1 ./...
if errorlevel 1 exit /b 1
go build -trimpath -ldflags="-H windowsgui -s -w" -o AutoGiamSM.exe .
if errorlevel 1 exit /b 1

echo === [4/4] Verify .NET 10 Client SelfTest ===
"game\NroClient250.exe" --selftest
if errorlevel 1 exit /b 1

echo === HOAN TAT v2.5.0! Mo AutoGiamSM.exe (Web UI: http://127.0.0.1:20312) ===
