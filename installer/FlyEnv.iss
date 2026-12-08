; FlyEnv.NET installer (Inno Setup 6).
; Build with: python tools/installer.py --rid win-x64
; Required defines (passed by the build script):
;   SourceDir    - self-contained publish directory (out/publish/win-x64)
;   OutputDir    - directory for the produced setup executable
;   AppVersion   - numeric version, e.g. 1.0.0
;   SetupBaseName- setup file base name (without .exe)

#define MyAppName "FlyEnv.NET"
#define MyAppPublisher "FlyEnv"
#define MyAppExeName "FlyEnv.Hosts.Desktop.exe"
#define MyAppId "{{6D1A6C2F-3B8B-4C57-9D5E-2E7C4A0F8B11}"

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#AppVersion}
AppPublisher={#MyAppPublisher}
; Per-user install by default: the app elevates per command (UAC), so installing
; itself does not need admin rights. Users can still choose "all users" in the
; privileges dialog; that path writes to Program Files and asks for UAC.
DefaultDirName={autopf}\FlyEnv.NET
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir={#OutputDir}
OutputBaseFilename={#SetupBaseName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
SetupIconFile=..\src\FlyEnv.Ui\Assets\flyenv.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
; Detect a running instance so files can be replaced instead of failing mid-copy.
AppMutex=Global\FlyEnv.Desktop
CloseApplications=yes
RestartApplications=no
MinVersion=10.0

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
