@echo off
setlocal
title Jarvis
cd /d "%~dp0"
if not exist "dist\v2\ItachiSpatial.exe" (
  echo Falta compilar Jarvis. Ejecuta setup.ps1.
  pause
  exit /b 1
)
powershell.exe -NoProfile -File "scripts\Iniciar-Jarvis.ps1"
if errorlevel 1 (pause & exit /b 1)
