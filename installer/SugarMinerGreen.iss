; Optional Inno Setup 6 script for SugarMiner Green
#define MyAppName "SugarMiner Green"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "SugarMiner"
#define MyAppExeName "SugarMinerGreen.exe"

[Setup]
AppId={{8D6B8E51-8A47-4B94-B1D1-6E0E23F5C001}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\SugarMinerGreen
DefaultGroupName={#MyAppName}
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename=SugarMinerGreen-InnoSetup-{#MyAppVersion}-win-x64
SetupIconFile=..\src\SugarMinerGreen.App\Assets\SugarMinerGreen.ico
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Files]
Source: "..\publish\win-x64-app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent
