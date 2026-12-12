@echo off
setlocal
cd /d "%~dp0"
echo [1/2] Compiling C++/C# mod binaries...
call "%~dp0build.cmd" || exit /b 1
echo [2/2] Building standalone SpotifyRadioBridgeSetup.exe...
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0installer\Build.ps1" || exit /b 1
echo.
echo Build complete: installer\dist\SpotifyRadioBridgeSetup.exe
