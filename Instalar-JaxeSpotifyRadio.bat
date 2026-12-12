@echo off
setlocal EnableDelayedExpansion
chcp 65001 >nul
cd /d "%~dp0"

if /i "%~1"=="--cli" goto :cli

:: 1. If the standalone GUI installer is next to this .bat or in installer\dist, launch it!
if exist "%~dp0SpotifyRadioBridgeSetup.exe" (
    start "" "%~dp0SpotifyRadioBridgeSetup.exe"
    exit /b 0
)
if exist "%~dp0installer\dist\SpotifyRadioBridgeSetup.exe" (
    start "" "%~dp0installer\dist\SpotifyRadioBridgeSetup.exe"
    exit /b 0
)

:cli
echo ============================================================
echo   Spotify Radio Bridge - Installer (CLI)
echo ============================================================
echo.

where node >nul 2>nul
if errorlevel 1 (
    echo [ERRO] Node.js nao encontrado e SpotifyRadioBridgeSetup.exe nao esta presente.
    echo Baixe o pacote completo (ZIP de Release) ou instale o Node.js.
    pause
    exit /b 1
)

:: Auto-detect Jaxe folder
set "JAXE_DIR="
if exist "C:\Games\Grand Theft Auto VI\jaxe\bin\jaxe.exe" set "JAXE_DIR=C:\Games\Grand Theft Auto VI\jaxe"
if not defined JAXE_DIR if exist "C:\Games\Grand Theft Auto VI\jaxe\jaxe.exe" set "JAXE_DIR=C:\Games\Grand Theft Auto VI\jaxe"
if not defined JAXE_DIR if exist "C:\Games\Jaxe\bin\jaxe.exe" set "JAXE_DIR=C:\Games\Jaxe"
if not defined JAXE_DIR if exist "%LOCALAPPDATA%\jaxe\bin\jaxe.exe" set "JAXE_DIR=%LOCALAPPDATA%\jaxe"
if not defined JAXE_DIR if exist "%~dp0..\jaxe\bin\jaxe.exe" set "JAXE_DIR=%~dp0..\jaxe"

if not defined JAXE_DIR (
    for /f "usebackq delims=" %%D in (`powershell -NoProfile -Command "foreach($d in [IO.DriveInfo]::GetDrives()){if($d.DriveType -eq 'Fixed'){foreach($p in @('Games\Grand Theft Auto VI\jaxe','Games\Jaxe','Jaxe')){ $f=Join-Path $d.Name $p; if((Test-Path (Join-Path $f 'bin\jaxe.exe')) -or (Test-Path (Join-Path $f 'jaxe.exe'))){ $f; break }}}}"`) do (
        if not defined JAXE_DIR set "JAXE_DIR=%%D"
    )
)

if not defined JAXE_DIR (
    set /p "JAXE_DIR=Digite o caminho da pasta do Jaxe (ex: C:\Games\Grand Theft Auto VI\jaxe): "
)

echo Pasta do Jaxe detectada: "%JAXE_DIR%"
echo.
echo  [1] Instalar Spotify Radio
echo  [2] Atualizar / Reparar (apos update do Jaxe ou mod)
echo  [3] Configurar / Testar Audio do Spotify
echo  [4] Desinstalar e Restaurar Jogo Original
echo  [5] Sair
echo.
set /p "OPT=Escolha uma opcao (1-5): "

if "%OPT%"=="1" node "%~dp0Install.mjs" install "%JAXE_DIR%"
if "%OPT%"=="2" node "%~dp0Install.mjs" update "%JAXE_DIR%"
if "%OPT%"=="3" node "%~dp0Install.mjs" audio "%JAXE_DIR%"
if "%OPT%"=="4" node "%~dp0Install.mjs" uninstall "%JAXE_DIR%"
if "%OPT%"=="5" exit /b 0

echo.
pause
