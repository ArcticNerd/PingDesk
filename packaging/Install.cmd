@echo off
setlocal EnableExtensions DisableDelayedExpansion
title PingDesk - Install
echo Run this installer as administrator on the Windows server.
if not exist "%~dp0App\Runtime\dotnet.exe" goto missing
if not exist "%~dp0App\PingDesk.dll" goto missing
"%~dp0App\Runtime\dotnet.exe" "%~dp0App\PingDesk.dll" --install
set "PD_RESULT=%ERRORLEVEL%"
echo.
if not "%PD_RESULT%"=="0" echo See the message above and START HERE.txt for help.
pause
exit /b %PD_RESULT%
:missing
echo Please extract the ENTIRE ZIP file first, including the App folder.
pause
exit /b 1
