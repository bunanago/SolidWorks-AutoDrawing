@echo off
setlocal
pushd "%~dp0" || exit /b 1
powershell.exe -NoProfile -File "%~dp0Build-Local.ps1"
set "result=%errorlevel%"
if not "%result%"=="0" echo Build failed. See README.md for the manual build instructions.
popd
pause
exit /b %result%
