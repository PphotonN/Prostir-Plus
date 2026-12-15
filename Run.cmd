@echo off
rem Starts the Prostir+ build from dist\app with the usual data folder (%LOCALAPPDATA%\Prostir).
rem On the first start Prostir+ takes over the settings of the earlier "Spaces" preview (a copy; the old folder stays).
rem   Run.cmd          in place of the Windows desktop
rem   Run.cmd window   test mode: the desktops open as ordinary windows
setlocal
cd /d "%~dp0"
if not exist dist\app\Prostir.exe call Build.cmd || exit /b 1
if /i "%~1"=="window" (
  start "" dist\app\Prostir.exe --windowed
) else (
  start "" dist\app\Prostir.exe
)
