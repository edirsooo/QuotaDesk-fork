@echo off
setlocal
title QuotaDesk - T3 Code e Habblaud
echo.
echo  T3 Code e Habblaud sao projetos independentes, baixados dos sites oficiais.
echo  O Habblaud usa Git, Node.js e Docker Desktop (grande; pode pedir para reiniciar).
echo.
echo  [1] T3 Code e Habblaud
echo  [2] So o T3 Code
echo  [3] So o Habblaud
echo  [4] Nenhum, sair
echo.
choice /c 1234 /n /m "Escolha (1 a 4): "
if errorlevel 4 exit /b 0
if errorlevel 3 set "Q=habblaud"& goto vai
if errorlevel 2 set "Q=t3"& goto vai
set "Q=todos"
:vai
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0EXTRAS.ps1" -Quais %Q%
echo.
pause
