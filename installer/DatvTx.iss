#define MyAppName "DATV-TX"
#ifndef MyAppVersion
  #define MyAppVersion "0.1.0-dev"
#endif
#define MyAppPublisher "M0CKE"
#define MyAppExeName "DatvTx.exe"

[Setup]
AppId={{6B0C3E7A-2F4D-4C61-9A1E-5D7F0B3C9E21}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\DatvTx
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
; renamed from "DATV TX (M0CKE)": use the new Start menu folder, not the one remembered from the old install
UsePreviousGroup=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\installer-output
OutputBaseFilename=DATV-TX-{#MyAppVersion}-Setup
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupIconFile=..\Assets\DatvTx.ico
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[Files]
Source: "..\out\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\RELEASE_NOTES.md"; DestDir: "{app}"; Flags: ignoreversion

[InstallDelete]
; shortcuts from before the rename to DATV-TX
Type: filesandordirs; Name: "{userprograms}\DATV TX (M0CKE)"
Type: filesandordirs; Name: "{commonprograms}\DATV TX (M0CKE)"
Type: files; Name: "{userdesktop}\DATV TX (M0CKE).lnk"
Type: files; Name: "{commondesktop}\DATV TX (M0CKE).lnk"

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{group}\{#MyAppName} Help"; Filename: "{app}\HELP.html"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent
