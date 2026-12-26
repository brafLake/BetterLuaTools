@echo off
setlocal
cd /d "%~dp0"
net session >nul 2>&1
if not "%errorlevel%"=="0" (
  echo Solicitando permissao de administrador...
  powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
  exit /b
)
title BetterLuaTools - Instalar
echo Instalando BetterLuaTools (LuaTools modificado + BetterSteamTools + Big Picture)...
echo.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" -Bootstrap
set "RC=%errorlevel%"
echo.
if "%RC%"=="0" (echo Instalacao concluida.) else (echo Instalacao terminou com codigo %RC% - veja as mensagens acima.)
pause
endlocal