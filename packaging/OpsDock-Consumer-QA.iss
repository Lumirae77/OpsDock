[Setup]
AppId={{B7D7E8A1-1D0B-4A4D-9F3C-7F7C0E9A2D31}
AppName=OpsDock
AppVersion=2.0.1
AppVerName=OpsDock 2.0.1 Consumer RC
AppPublisher=Independent user project
DefaultDirName={localappdata}\Programs\OpsDock
DefaultGroupName=OpsDock
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
AppMutex=Local\OpsDock.RC6.ScreenView
CloseApplications=no
RestartApplications=no
UninstallDisplayIcon={app}\OpsDock.App.exe
SetupIconFile=..\assets\brand\OpsDock.Taskbar.ico
OutputDir=..\release
OutputBaseFilename=OpsDock-Setup
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
Uninstallable=yes
VersionInfoCompany=Independent user project
VersionInfoProductName=OpsDock
VersionInfoVersion=2.0.1

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Files]
Source: "..\consumer-payload\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\OpsDock"; Filename: "{app}\OpsDock.App.exe"; WorkingDir: "{app}"
