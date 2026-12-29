@echo off
setlocal DisableDelayedExpansion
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

if not exist "%~dp0node.exe" (
    where node >nul 2>nul
    if errorlevel 1 (
        echo Node.js nao encontrado. Use o pacote CLI completo.
        exit /b 1
    )
)
echo Pastas detectadas. Selecione a pasta do executavel do jogo dentro do port.
call "%~dp0SpotifyRadio.cmd" detect
if errorlevel 1 exit /b 1
set "RUNNER_DIR="
set /p "RUNNER_DIR=Pasta do port ou executavel do runner VISE: "
if not defined RUNNER_DIR exit /b 1
set "RUNNER_DIR=%RUNNER_DIR:"=%"
if not defined RUNNER_DIR exit /b 1
echo.
echo  [1] Instalar Spotify Radio
echo  [2] Atualizar / Reparar
echo  [3] Configurar / Testar Audio do Spotify
echo  [4] Desinstalar e Restaurar Jogo Original
echo  [5] Sair
choice /c 12345 /n /m "Escolha uma opcao (1-5): "
if errorlevel 5 exit /b 0
if errorlevel 4 goto uninstall
if errorlevel 3 goto audio
if errorlevel 2 goto update
if errorlevel 1 goto install
exit /b 1
:install
set "ACTION=install"
goto run
:update
set "ACTION=update"
goto run
:audio
set "ACTION=audio"
goto run
:uninstall
set "ACTION=uninstall"
:run
"%~dp0SpotifyRadio.cmd" %ACTION% "%RUNNER_DIR%"
