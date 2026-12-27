@echo off
rem 以脚本所在目录定位构建入口，允许从任意工作目录启动。
setlocal
rem Use the script location so double-clicking works from any directory.
rem Optional: build-and-run.cmd "-curseforgekey=KEY" -NoLaunch
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-and-run.ps1" %*
set "result=%errorlevel%"
if not "%result%"=="0" echo Build or launch failed. See the error above.
pause
exit /b %result%
