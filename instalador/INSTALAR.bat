@echo off
setlocal
title Instalar QuotaDesk
echo.
echo  O que instalar?
echo.
echo  [1] Completo: QuotaDesk + T3 Code + Habblaud  (recomendado)
echo  [2] So o QuotaDesk: painel de cotas e Central classica
echo  [3] QuotaDesk + T3 Code
echo  [4] QuotaDesk + Habblaud
echo  [5] Cancelar
echo.
echo  T3 Code e Habblaud sao projetos independentes, baixados dos sites oficiais.
echo  O Habblaud usa Git, Node.js e Docker Desktop (grande; pode pedir para reiniciar).
echo  Da para adicionar depois, com o EXTRAS.bat.
echo.
choice /c 12345 /n /m "Escolha (1 a 5): "
set "OP=%errorlevel%"
if "%OP%"=="5" exit /b 0
if "%OP%"=="0" exit /b 1
set "Q="
if "%OP%"=="1" set "Q=todos"
if "%OP%"=="3" set "Q=t3"
if "%OP%"=="4" set "Q=habblaud"
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0INSTALAR.ps1"
if errorlevel 1 (
 echo A instalacao nao foi concluida. Leia o aviso acima.
 pause
 exit /b 1
)
if defined Q powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0EXTRAS.ps1" -Quais %Q%
echo.
pause
