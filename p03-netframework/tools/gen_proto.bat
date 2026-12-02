@echo off
chcp 65001 >nul
setlocal

set ROOT=%~dp0..
set PROTOC=%ROOT%\tools\protoc\protoc.exe
set SRC=%ROOT%\proto
set OUT=%ROOT%\client\Generated

if not exist "%OUT%" mkdir "%OUT%"

"%PROTOC%" --proto_path="%SRC%" --csharp_out="%OUT%" "%SRC%\game.proto"
if errorlevel 1 (
  echo [FAIL] proto generate failed
  exit /b 1
)
echo [OK] generated to %OUT%
endlocal
