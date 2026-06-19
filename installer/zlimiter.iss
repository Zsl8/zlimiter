; ============================================================================
;  ZLimiter - Inno Setup installer script
;
;  Builds a single self-contained ZLimiterSetup.exe that installs the desktop
;  app + background service (self-contained .NET, no runtime install), bundles
;  the WinDivert packet-filter driver, registers/starts the service, and ships a
;  clean uninstaller.
;
;  UPGRADE SAFETY: before copying files the installer stops the service, kills
;  the engine + UI, and unloads the WinDivert driver so WinDivert64.sys is not
;  locked. If we could free it, the driver is replaced immediately (no reboot).
;  If it is genuinely still locked, ONLY then is the replacement scheduled for
;  the next reboot - so normal upgrades never force a restart, and they never
;  show the "access denied / skip this file" error.
; ============================================================================

#define AppName        "ZLimiter"
#define AppVersion      "1.0.0"
#define AppPublisher    "ZLimiter"
#define AppExe          "ZLimiter.exe"
#define ServiceExe      "ZLimiter.Service.exe"
#define ServiceName     "ZLimiterService"
#define AppMutexName    "ZLimiter.UI.SingleInstance"

[Setup]
AppId={{B7E9C3A2-5F4D-4E8B-9C1A-2D6F8A0B3C71}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=auto
AllowNoIcons=yes
OutputDir=..\dist
OutputBaseFilename=ZLimiterSetup
Compression=lzma2/max
SolidCompression=yes
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
; Installs/replaces a kernel driver + service -> always elevated.
PrivilegesRequired=admin
; Restart Manager closes the running UI (matched via the app mutex); the engine
; is stopped explicitly in [Code] PrepareToInstall.
CloseApplications=yes
RestartApplications=no
AppMutex={#AppMutexName}
SetupIconFile=..\src\ZLimiter.UI\Assets\zlimiter.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
LicenseFile=..\LICENSE.txt
MinVersion=10.0.17763

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon";      Description: "Create a &desktop shortcut"; GroupDescription: "Shortcuts:"
Name: "startwithwindows"; Description: "Start {#AppName} automatically when I sign in"; GroupDescription: "Startup:"; Flags: unchecked

[Files]
; Everything except the kernel driver (.sys), which gets conditional entries below.
Source: "..\publish\app\*"; DestDir: "{app}"; Excludes: "WinDivert64.sys"; \
    Flags: recursesubdirs createallsubdirs ignoreversion
; Driver replaced NOW when we managed to unload it (the normal case)...
Source: "..\publish\app\WinDivert64.sys"; DestDir: "{app}"; \
    Flags: ignoreversion uninsrestartdelete skipifsourcedoesntexist; Check: DriverNotLocked
; ...or scheduled for the next reboot if it is somehow still locked.
Source: "..\publish\app\WinDivert64.sys"; DestDir: "{app}"; \
    Flags: ignoreversion restartreplace uninsrestartdelete skipifsourcedoesntexist; Check: DriverIsLocked
Source: "..\LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}";            Filename: "{app}\{#AppExe}"; IconFilename: "{app}\zlimiter.ico"
Name: "{group}\Uninstall {#AppName}";  Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}";      Filename: "{app}\{#AppExe}"; IconFilename: "{app}\zlimiter.ico"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; \
    ValueType: string; ValueName: "{#AppName}"; \
    ValueData: """{app}\{#AppExe}"" --tray"; \
    Tasks: startwithwindows; Flags: uninsdeletevalue

[Run]
; Register the engine service (idempotent across upgrades) and start it.
Filename: "{sys}\sc.exe"; \
    Parameters: "create {#ServiceName} binPath= ""{app}\{#ServiceExe}"" start= auto DisplayName= ""ZLimiter Network Engine"""; \
    StatusMsg: "Installing the ZLimiter engine service..."; Flags: runhidden
Filename: "{sys}\sc.exe"; \
    Parameters: "config {#ServiceName} binPath= ""{app}\{#ServiceExe}"" start= auto"; \
    Flags: runhidden
Filename: "{sys}\sc.exe"; \
    Parameters: "description {#ServiceName} ""Per-application network monitoring and bandwidth limiting engine for ZLimiter."""; \
    Flags: runhidden
; Only start the engine now if no reboot is pending (otherwise the new driver
; isn't in place yet - it will start on next boot via start=auto).
Filename: "{sys}\sc.exe"; Parameters: "start {#ServiceName}"; \
    StatusMsg: "Starting the ZLimiter engine..."; Flags: runhidden; Check: DriverNotLocked

Filename: "{app}\{#AppExe}"; Description: "Launch {#AppName} now"; \
    Flags: nowait postinstall skipifsilent; Check: DriverNotLocked

[UninstallRun]
; Stop + remove the engine and the WinDivert driver BEFORE files are deleted.
Filename: "{sys}\sc.exe";       Parameters: "stop {#ServiceName}";   Flags: runhidden; RunOnceId: "StopSvc"
Filename: "{sys}\taskkill.exe"; Parameters: "/f /im {#ServiceExe}";  Flags: runhidden; RunOnceId: "KillSvcExe"
Filename: "{sys}\taskkill.exe"; Parameters: "/f /im {#AppExe}";      Flags: runhidden; RunOnceId: "KillUi"
Filename: "{sys}\sc.exe";       Parameters: "delete {#ServiceName}"; Flags: runhidden; RunOnceId: "DelSvc"
Filename: "{sys}\sc.exe";       Parameters: "stop WinDivert";        Flags: runhidden; RunOnceId: "StopWd"
Filename: "{sys}\sc.exe";       Parameters: "delete WinDivert";      Flags: runhidden; RunOnceId: "DelWd"

[Code]
var
  gDriverLocked: Boolean;

function DriverNotLocked: Boolean;
begin
  Result := not gDriverLocked;
end;

function DriverIsLocked: Boolean;
begin
  Result := gDriverLocked;
end;

{ Stops the engine and unloads the WinDivert driver so its .sys is not locked
  when the new files are copied. Safe to call when nothing is running. }
procedure StopEngine();
var
  rc: Integer;
begin
  { 1) Stop the installed Windows service (if present). }
  Exec(ExpandConstant('{sys}\sc.exe'), 'stop {#ServiceName}', '', SW_HIDE, ewWaitUntilTerminated, rc);

  { 2) Kill any engine process - covers the service host AND a console instance
       started from the UI's "Start engine" button. Closing the process releases
       its WinDivert handle, which auto-unloads the driver. }
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /im {#ServiceExe}', '', SW_HIDE, ewWaitUntilTerminated, rc);

  { 3) Close the UI in case Restart Manager did not. }
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /im {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, rc);

  { 4) Give the kernel a moment, then stop/remove the WinDivert driver service. }
  Sleep(1500);
  Exec(ExpandConstant('{sys}\sc.exe'), 'stop WinDivert', '', SW_HIDE, ewWaitUntilTerminated, rc);
  Exec(ExpandConstant('{sys}\sc.exe'), 'delete WinDivert', '', SW_HIDE, ewWaitUntilTerminated, rc);
  Sleep(800);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  sysFile, dllFile: String;
begin
  StopEngine();

  { Free the user-mode library (engine is dead, so this normally succeeds). }
  dllFile := ExpandConstant('{app}\WinDivert.dll');
  if FileExists(dllFile) then
    DeleteFile(dllFile);

  { Probe the driver: if we can delete the old .sys it was unlocked (and the new
    one installs fresh now). If delete fails it is still locked -> reboot-replace. }
  sysFile := ExpandConstant('{app}\WinDivert64.sys');
  gDriverLocked := False;
  if FileExists(sysFile) then
    gDriverLocked := not DeleteFile(sysFile);

  if gDriverLocked then
    NeedsRestart := True;

  Result := '';
end;

{ Stop the engine before uninstall, and offer to remove saved rules afterward. }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usUninstall then
    StopEngine();

  if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{commonappdata}\ZLimiter');
    if DirExists(DataDir) then
    begin
      if MsgBox('Also remove your saved ZLimiter rules and settings?' #13#10#13#10 + DataDir,
                mbConfirmation, MB_YESNO) = IDYES then
        DelTree(DataDir, True, True, True);
    end;
  end;
end;
