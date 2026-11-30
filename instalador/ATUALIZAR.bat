@echo off
title Atualizar QuotaDesk
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0ATUALIZAR.ps1"
echo.
pause
