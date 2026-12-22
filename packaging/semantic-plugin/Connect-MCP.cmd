@echo off
setlocal
set "OPSDOCK_DATA_HOME=%~dp0CandidateProfile"
powershell.exe -NoProfile -File "%~dp0Connect-MCP.ps1" %*
if errorlevel 1 (
  echo MCP setup failed. Check the package files and profile.
  pause
  exit /b 1
)
echo.
echo Copy the command above and run it in PowerShell once.
echo Start OpsDock with RunCandidate.cmd before using controls.
echo Or generate a personal plugin archive: Connect-MCP.cmd -PluginZip OpsDock-Personal.zip
pause
