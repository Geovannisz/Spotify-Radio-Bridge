@echo off
setlocal
cd /d "%~dp0.."
for /f "usebackq delims=" %%I in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do call "%%I\VC\Auxiliary\Build\vcvars64.bat" >nul
if not exist build\test\a mkdir build\test\a
if not exist build\test\b mkdir build\test\b
cd build\test
cl /nologo /LD /MT ..\..\tests\MockHost.cpp /link /out:a\ViceHook.dll || exit /b 1
copy /y a\ViceHook.dll b\ >nul
copy /y ..\mods\zSpotifyRadioTrial.dll b\ >nul
python ..\..\tests\host.py dual || exit /b 1
python ..\..\tests\host.py single || exit /b 1
python ..\..\tests\host.py reverse || exit /b 1
if not exist a\plugins mkdir a\plugins
copy /y ..\mods\zSpotifyRadioTrial.dll a\plugins\zSpotifyRadioTrial.asi >nul || exit /b 1
python ..\..\tests\host.py asi || exit /b 1
