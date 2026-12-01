Set shell = CreateObject("WScript.Shell")
Set fso = CreateObject("Scripting.FileSystemObject")
appDir = shell.ExpandEnvironmentStrings("%LOCALAPPDATA%") & "\DesktopCommanderRemote"
scriptPath = fso.BuildPath(appDir, "OpsDock.ps1")
command = "powershell.exe -STA -NoLogo -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File """ & scriptPath & """ -AutoStart"
shell.Run command, 0, False