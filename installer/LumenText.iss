#define AppName "Lumen Text"
#define AppVersion "1.2.3"
#define AppExe "LumenText.exe"
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish\Release\win-x64"
#endif
#if !FileExists(PublishDir + "\release-build.json")
  #error "Run scripts\Build-Installer.ps1 to publish and verify the Release build before compiling the installer."
#endif

[Setup]
AppId={{82B37B76-061D-4A5B-93B5-9C8B8197980F}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=Lumen Text
DefaultDirName={autopf}\Lumen Text
UsePreviousAppDir=no
DefaultGroupName=Lumen Text
DisableProgramGroupPage=yes
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\artifacts\installer
OutputBaseFilename=LumenText-Setup-{#AppVersion}-win-x64
SetupIconFile=..\src\LumenText.App\Assets\LumenText.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
VersionInfoVersion={#AppVersion}.0
VersionInfoDescription=Lumen Text Installer
LicenseFile=..\LICENSE.txt

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked
Name: "contextmenu"; Description: "Add Open with Lumen Text to File Explorer"; GroupDescription: "Integration:"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE.txt"; DestDir: "{app}"; DestName: "LumenText-LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Lumen Text"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\Lumen Text"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
Root: HKA; Subkey: "Software\Microsoft\Windows\CurrentVersion\App Paths\LumenText.exe"; ValueType: string; ValueData: "{app}\{#AppExe}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\*\shell\LumenText"; ValueType: string; ValueData: "Open with Lumen Text"; Tasks: contextmenu; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\*\shell\LumenText"; ValueName: "Icon"; ValueType: string; ValueData: "{app}\{#AppExe}"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\*\shell\LumenText\command"; ValueType: string; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: contextmenu

[Run]
Filename: "{app}\{#AppExe}"; Description: "Launch Lumen Text"; Flags: nowait postinstall skipifsilent
