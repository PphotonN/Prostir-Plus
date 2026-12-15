@echo off
rem Builds Prostir+ (needs the .NET 8 SDK; Node runs the layout tests).
rem   Build.cmd            the program, framework-dependent, into dist\app
rem   Build.cmd installer  one self-contained Setup.exe into dist\installer
setlocal
cd /d "%~dp0"
node --test tests\layout.test.mjs || exit /b 1
if /i "%~1"=="installer" (
  powershell -NoProfile -ExecutionPolicy Bypass -File installer\build-installer.ps1 || exit /b 1
  exit /b 0
)
dotnet publish src\Prostir.csproj -c Release -r win-x64 --self-contained false -o dist\app -v:q -nologo || exit /b 1
echo.
echo Built: %~dp0dist\app\Prostir.exe
