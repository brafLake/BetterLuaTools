@echo off
setlocal
cd /d "%~dp0"
net session >nul 2>&1
if not "%errorlevel%"=="0" (
  echo Solicitando permissao de administrador...
  powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
  exit /b
)
title BetterLuaTools - Desinstalar
echo Desinstalando BetterLuaTools e restaurando os arquivos originais...
echo.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall.ps1"
set "RC=%errorlevel%"
echo.
if "%RC%"=="0" (echo Desinstalacao concluida.) else (echo Desinstalacao terminou com codigo %RC% - veja as mensagens acima.)
pause
endlocal