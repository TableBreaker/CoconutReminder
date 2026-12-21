@echo off
setlocal
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0taskhub.ps1" %*
exit /b %ERRORLEVEL%
