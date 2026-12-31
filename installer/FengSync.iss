; FengSync per-user installer.
; Build with scripts\Build-Installer.ps1 after publishing the release folder.
#ifndef AppVersion
  #define AppVersion "0.3.4"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish\win-x64"
#endif

#define AppName "FengSync"

[Setup]
AppId={{8D6D1A54-3B7E-4E5A-9C2F-71B0D5E6F3A2}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=zoollcar
AppPublisherURL=https://github.com/zoollcar/feng-sync
DefaultDirName={localappdata}\Programs\FengSync
DefaultGroupName=FengSync
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\artifacts
OutputBaseFilename=FengSync-{#AppVersion}-win-x64-Setup
SetupIconFile=..\src\FengSync\Assets\Branding\FengSync.ico
UninstallDisplayIcon={app}\FengSync.exe
Compression=lzma2/max
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
CloseApplicationsFilter=FengSync.exe,FengDriver.exe,FengLan.exe,FengSync.Cli.exe
RestartApplications=no
WizardStyle=modern

[Languages]
Name: "chinesesimplified"; MessagesFile: "Languages\ChineseSimplified.isl"

[InstallDelete]
Type: files; Name: "{app}\FengSync.Updater.exe"
Type: files; Name: "{app}\release-manifest.json"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\FengSync"; Filename: "{app}\FengSync.exe"; WorkingDir: "{app}"
Name: "{group}\FengDriver"; Filename: "{app}\FengDriver.exe"; WorkingDir: "{app}"
Name: "{group}\FengLan"; Filename: "{app}\FengLan.exe"; WorkingDir: "{app}"
Name: "{group}\卸载 FengSync"; Filename: "{uninstallexe}"

[Run]
Filename: "{app}\FengSync.exe"; Description: "启动 FengSync"; Flags: nowait postinstall skipifsilent
Filename: "{app}\FengSync.exe"; Parameters: "--updated-from {code:GetUpdatedFromParam}"; Flags: nowait; Check: ShouldRelaunch

[Code]
function ShouldRelaunch(): Boolean;
begin
  Result := ExpandConstant('{param:RELAUNCH|0}') = '1';
end;

function GetUpdatedFromParam(Param: String): String;
begin
  Result := ExpandConstant('{param:UPDATEDFROM|}');
end;
