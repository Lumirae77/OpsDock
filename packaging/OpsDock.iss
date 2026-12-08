#define AppName "OpsDock"
#define AppVersion "2.0.1"
#define AppPublisher "Independent user project"
#define AppExeName "OpsDock.App.exe"

[Setup]
AppId={{B7D7E8A1-1D0B-4A4D-9F3C-7F7C0E9A2D31}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL=https://github.com/Lumirae77/OpsDock
AppSupportURL=https://github.com/Lumirae77/OpsDock/issues
DefaultDirName={localappdata}\Programs\OpsDock
DefaultGroupName=OpsDock
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
AppMutex=Local\OpsDock.DesktopCommanderRemote
CloseApplications=yes
RestartApplications=no
UninstallDisplayName=OpsDock 2.0.1
UninstallDisplayIcon={app}\{#AppExeName}
SetupIconFile=..\OpsDock.ico
OutputDir=..\artifacts\installer
OutputBaseFilename=OpsDock-Setup-2.0.1-x64
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
Uninstallable=yes
VersionInfoCompany=Independent user project
VersionInfoDescription=Unofficial local control and diagnostics panel for Desktop Commander Remote
VersionInfoProductName=OpsDock
VersionInfoProductVersion={#AppVersion}
VersionInfoVersion={#AppVersion}

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "Создать ярлык на рабочем столе"; GroupDescription: "Дополнительные ярлыки:"; Flags: unchecked
Name: "disablelegacy"; Description: "Отключить автозапуск OpsDock 1.6.0, сохранив старый ярлык для отката"; GroupDescription: "Миграция старой версии:"; Flags: unchecked

[Files]
Source: "..\artifacts\publish\self-contained\OpsDock.App.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\artifacts\publish\self-contained\Receiver\OpsDock.ScreenReceiver.exe"; DestDir: "{app}\Receiver"; Flags: ignoreversion
Source: "..\OpsDock.ico"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}\docs"; DestName: "README.md"; Flags: ignoreversion
Source: "..\docs\ARCHITECTURE.md"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "..\docs\DATA-MIGRATION.md"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "..\docs\INSTALLATION.md"; DestDir: "{app}\docs"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\OpsDock"; Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\{#AppExeName}"; WorkingDir: "{app}"
Name: "{autodesktop}\OpsDock"; Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\{#AppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Запустить OpsDock"; Flags: nowait postinstall skipifsilent

[Code]
procedure DisableLegacyStartupIfRequested;
var
  StartupLink, BackupDirectory, BackupPath, TargetPath, Arguments, Stamp: string;
  ShellObject, ShortcutObject: Variant;
begin
  if not WizardIsTaskSelected('disablelegacy') then
    exit;

  StartupLink := ExpandConstant('{userstartup}\OpsDock.lnk');
  if not FileExists(StartupLink) then
    exit;

  try
    ShellObject := CreateOleObject('WScript.Shell');
    ShortcutObject := ShellObject.CreateShortcut(StartupLink);
    TargetPath := ShortcutObject.TargetPath;
    Arguments := ShortcutObject.Arguments;
    TargetPath := Lowercase(TargetPath);
    Arguments := Lowercase(Arguments);
  except
    MsgBox('Не удалось проверить старый ярлык OpsDock. Он оставлен без изменений.', mbError, MB_OK);
    exit;
  end;

  if (ExtractFileName(TargetPath) <> 'wscript.exe') or
     (Pos('startopsdock.vbs', Arguments) = 0) then
  begin
    MsgBox('Найден OpsDock.lnk, но его назначение не совпадает с известным launcher старой версии. Ярлык оставлен без изменений.', mbInformation, MB_OK);
    exit;
  end;

  BackupDirectory := ExpandConstant('{localappdata}\DesktopCommanderRemote\legacy');
  if not ForceDirectories(BackupDirectory) then
  begin
    MsgBox('Не удалось создать каталог резервной копии старого ярлыка. Автозапуск старой версии не изменён.', mbError, MB_OK);
    exit;
  end;

  BackupPath := BackupDirectory + '\OpsDock-1.6.0-Startup.lnk';
  if FileExists(BackupPath) then
  begin
    Stamp := GetDateTimeString('yyyymmdd-hhnnss', '-', ':');
    BackupPath := BackupDirectory + '\OpsDock-1.6.0-Startup-' + Stamp + '.lnk';
  end;

  if not CopyFile(StartupLink, BackupPath, False) then
  begin
    MsgBox('Не удалось сохранить резервную копию старого ярлыка. Он оставлен без изменений.', mbError, MB_OK);
    exit;
  end;

  if not DeleteFile(StartupLink) then
    MsgBox('Резервная копия создана, но старый ярлык не удалось отключить. Удалите его вручную после проверки новой версии.', mbError, MB_OK);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    DisableLegacyStartupIfRequested;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RunValue, ExpectedValue: string;
begin
  if CurUninstallStep = usUninstall then
  begin
    ExpectedValue := '"' + ExpandConstant('{app}\OpsDock.App.exe') + '"';
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'OpsDock', RunValue) and
       (CompareText(RunValue, ExpectedValue) = 0) then
      RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'OpsDock');
  end;
end;
