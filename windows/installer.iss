; Inno Setup script for the Windows installer. CI builds it with: ISCC /DAppVersion=<version> windows\installer.iss
; It installs for the current user only, so it needs no admin rights and the launcher can update itself in place.
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#define AppName "Fuzzy Macro Launcher"
#define AppExe "Fuzzy Macro Launcher.exe"

[Setup]
AppId={{6B0F4C1E-3D2A-4E57-9C8B-5A7E1F2D9B40}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=Fuzzy Team
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile=..\assets\icon.ico
UninstallDisplayIcon={app}\{#AppExe}
OutputDir=..\dist
OutputBaseFilename=Fuzzy-Macro-Launcher-{#AppVersion}-Windows-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Files]
Source: "..\build\windows\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\build\windows\{#AppExe}.config"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\build\windows\remote\*"; DestDir: "{app}\remote"; Excludes: "__pycache__"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Run]
Filename: "{app}\{#AppExe}"; Description: "Open {#AppName}"; Flags: nowait postinstall skipifsilent
