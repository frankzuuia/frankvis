@echo off
setlocal
title Jarvis - Reconocimiento de voz
cd /d "%~dp0"
powershell.exe -NoProfile -File "scripts\Instalar-Voz.ps1"
if errorlevel 1 (pause & exit /b 1)
pause
