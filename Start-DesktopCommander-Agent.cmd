@echo off
setlocal
set "DCR_LOG=%LOCALAPPDATA%\DesktopCommanderRemote\RemoteAgent.log"
echo ==== [%date% %time%] Remote agent launcher started ====>> "%DCR_LOG%"
powershell.exe -NoProfile -Command "irm -ErrorAction Stop https://raw.githubusercontent.com/wonderwhy-er/DesktopCommanderMCP/main/scripts/remote/remote-windows.ps1 | iex" >> "%DCR_LOG%" 2>&1
set "DCR_EXIT=%ERRORLEVEL%"
echo ==== Remote launcher exited with code %DCR_EXIT% ====>> "%DCR_LOG%"
exit /b %DCR_EXIT%