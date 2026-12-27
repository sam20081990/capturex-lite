; Inno Setup script for CaptureX.
; CaptureX Lite. Run build.ps1, which publishes the app and then compiles this script.

#define Edition "Lite"

#define MyAppName "CaptureX " + Edition
#define MyAppVersion "1.2.0"
#define MyAppIcon "..\assets\AppIcon_Lite.ico"
#define MyAppId "{{A7C5E291-4F12-4A9D-B8E7-2D6F31C5A904}}"
#define MyAppPublisher "Soumyadip Mitra"
#define MyAppExeName "CaptureX.exe"

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
OutputBaseFilename=CaptureX_{#Edition}_Setup
OutputDir=..\dist
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
SetupIconFile={#MyAppIcon}
WizardStyle=modern
UninstallDisplayIcon={app}\CaptureX_{#Edition}.ico
; Ask Setup itself to try to close/restart any running instance of the app rather than
; just warning about locked files - reduces (but doesn't eliminate) the "files in use"
; prompt if you forget to close the app before installing an update.
CloseApplications=yes
RestartApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional shortcuts:"

[Files]
; Everything dotnet publish produced for the app itself. build.ps1 also puts ffmpeg there
; so the published app can run, but it is packed once, from installer\ffmpeg\, below.
Source: "..\src\CaptureX\bin\Release\net8.0-windows10.0.26100.0\win-x64\publish\*"; \
    DestDir: "{app}"; Excludes: "\ffmpeg"; Flags: ignoreversion recursesubdirs createallsubdirs
; Install the edition-specific icon into the application directory. Shortcuts must
; reference an icon that exists on the installed machine, not the build-time source path.
Source: {#MyAppIcon}; DestDir: "{app}"; DestName: "CaptureX_{#Edition}.ico"; Flags: ignoreversion
; Licence and third-party notices
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
; User manual (PDF), with its own Start menu shortcut
Source: "..\docs\CaptureX_{#Edition}_Manual.pdf"; DestDir: "{app}"; Flags: ignoreversion
; ffmpeg.exe (and its licence) - build.ps1 puts it in installer\ffmpeg\
Source: "ffmpeg\*"; DestDir: "{app}\ffmpeg"; Flags: ignoreversion recursesubdirs createallsubdirs skipifsourcedoesntexist

[Icons]
; Explicitly reference the installed edition-specific ICO. This prevents a broken
; shortcut caused by pointing Windows at the build machine's source-tree icon.
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\CaptureX_{#Edition}.ico"; IconIndex: 0
Name: "{group}\{#MyAppName} User Manual"; Filename: "{app}\CaptureX_{#Edition}_Manual.pdf"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"; IconFilename: "{app}\CaptureX_{#Edition}.ico"; IconIndex: 0
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\CaptureX_{#Edition}.ico"; IconIndex: 0; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}"
