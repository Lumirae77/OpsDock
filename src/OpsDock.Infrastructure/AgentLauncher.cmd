@echo off
setlocal
set "DCR_LOG=%~dp0RemoteAgent.log"
set "DCR_NPX="
if exist "%ProgramFiles%\nodejs\npx.cmd" set "DCR_NPX=%ProgramFiles%\nodejs\npx.cmd"
if not defined DCR_NPX for /f "delims=" %%I in ('where.exe npx.cmd 2^>nul') do if not defined DCR_NPX set "DCR_NPX=%%I"
if not defined DCR_NPX (
  echo NPX not found. Install Node.js LTS.>> "%DCR_LOG%"
  exit /b 1
)
if /i "%~1"=="--check" (
  echo NPX: "%DCR_NPX%"
  exit /b 0
)
echo ==== [%date% %time%] Remote agent launcher started ====>> "%DCR_LOG%"
call "%DCR_NPX%" --yes @wonderwhy-er/desktop-commander@latest remote >> "%DCR_LOG%" 2>&1
set "DCR_EXIT=%ERRORLEVEL%"
echo ==== Remote launcher exited with code %DCR_EXIT% ====>> "%DCR_LOG%"
exit /b %DCR_EXIT%
