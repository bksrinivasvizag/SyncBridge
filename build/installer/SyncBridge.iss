; SyncBridge installer for Windows (Inno Setup 6).
; Build it with build\build-installer.ps1, which publishes the app first and passes AppVersion and SourceDir.
;
; What it does:
;  - installs for the current user (no admin needed), or for all users if chosen at the start
;  - Start menu shortcut, optional desktop shortcut, optional start at sign-in
;  - appears in Settings > Apps > Installed apps with an Uninstall button
;  - closes a running SyncBridge cleanly before upgrading or uninstalling
;  - uninstall removes the program and its start-up entry, and asks before deleting jobs and settings.
;    Synced files, their .syncdata history folders and rclone cloud accounts are never touched.

#define AppName "SyncBridge"
#define AppExe "SyncBridge.exe"
#ifndef AppVersion
  #define AppVersion "0.2.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\..\dist\installer-files"
#endif

[Setup]
AppId={{6E2B9C41-3A7D-4F58-B1E6-92C4D7A15F03}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
VersionInfoVersion={#AppVersion}
VersionInfoDescription={#AppName} Setup
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=..\..\dist
OutputBaseFilename=SyncBridge-Setup-{#AppVersion}
SetupIconFile=..\..\src\SyncBridge.Desktop\Assets\syncbridge.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "startup"; Description: "Start SyncBridge when I sign in (runs in the tray; needed for automatic sync)"; GroupDescription: "Start-up:"
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; Remove files left by an older version before copying the new ones.
Type: filesandordirs; Name: "{app}\*.dll"

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; Comment: "Back up and sync folders"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; Same value the app's own "Start when I sign in" setting writes, so the two stay in step.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#AppName}"; \
  ValueData: """{app}\{#AppExe}"" --minimized"; Tasks: startup; Flags: uninsdeletevalue

[Run]
Filename: "{app}\{#AppExe}"; Description: "Open SyncBridge now"; Flags: nowait postinstall skipifsilent

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';

{ Asks a SyncBridge running from AppDir to quit, then ends any copy from that folder that is still running.
  Copies running from other folders are left alone. }
procedure CloseRunningApp(AppDir: String);
var
  ResultCode: Integer;
  PsDir: String;
begin
  if FileExists(AppDir + '\{#AppExe}') then
    Exec(AppDir + '\{#AppExe}', '--quit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  PsDir := AppDir;
  StringChangeEx(PsDir, '''', '''''', True);
  Exec('powershell.exe',
    '-NoProfile -ExecutionPolicy Bypass -Command "Get-Process -Name SyncBridge -ErrorAction SilentlyContinue | ' +
    'Where-Object { $_.Path -like ''' + PsDir + '\*'' } | Stop-Process -Force"',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseRunningApp(ExpandConstant('{app}'));
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  CloseRunningApp(ExpandConstant('{app}'));
  Result := True;
end;

{ Copies the jobs to Documents\SyncBridge Backups, where a new installation finds and offers them. }
function BackupJobs(DataDir: String): Boolean;
var
  BackupDir: String;
begin
  Result := True;
  if not FileExists(DataDir + '\jobs.json') then Exit;
  BackupDir := ExpandConstant('{userdocs}\SyncBridge Backups');
  ForceDirectories(BackupDir);
  Result := FileCopy(DataDir + '\jobs.json',
    BackupDir + '\SyncBridge-jobs-before-uninstall-' + GetDateTimeString('yyyy-mm-dd_hhnnss', '-', '-') + '.json', False);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RunValue, DataDir: String;
begin
  if CurUninstallStep <> usPostUninstall then Exit;

  { The start-up entry may have been turned on from inside the app; remove it if it points here. }
  if RegQueryStringValue(HKCU, RunKey, '{#AppName}', RunValue) then
    if Pos(Lowercase(ExpandConstant('{app}')), Lowercase(RunValue)) > 0 then
      RegDeleteValue(HKCU, RunKey, '{#AppName}');

  DataDir := ExpandConstant('{localappdata}\{#AppName}');
  if DirExists(DataDir) then
    if SuppressibleMsgBox(
         'Also delete your SyncBridge jobs, settings and logs?' + #13#10#13#10 +
         'Choose No to keep them, so a later reinstall picks up where you left off.' + #13#10#13#10 +
         'If you choose Yes, a copy of your jobs is saved first in Documents\SyncBridge Backups, ' +
         'and a new installation offers to restore it.' + #13#10#13#10 +
         'Your synced files, their .syncdata history folders and your cloud accounts are never deleted.',
         mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
    begin
      if BackupJobs(DataDir) then
        DelTree(DataDir, True, True, True)
      else
        SuppressibleMsgBox('The jobs could not be backed up, so they were kept in ' + DataDir + '.',
          mbError, MB_OK, IDOK);
    end;
end;
