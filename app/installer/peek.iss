; Peek 2 installer: per-user setup (no admin prompt) so in-app updates run silently.
; Same AppId and folder as Peek 0.1.x, so 0.1.x updates itself to 2.x in place.
#ifndef AppVersion
  #error Pass /DAppVersion=<version> (Publish.ps1 does this).
#endif
#define StageDir "..\dist\stage"
#if !FileExists(SourcePath + StageDir + "\peek.exe")
  #error dist\stage\peek.exe is missing. Run Publish.ps1.
#endif

[Setup]
AppId=Peek
AppName=Peek
AppVersion={#AppVersion}
AppVerName=Peek {#AppVersion}
AppPublisher=Peek
AppPublisherURL=https://github.com/minhhoang140800/Peek
AppSupportURL=https://github.com/minhhoang140800/Peek/issues
AppUpdatesURL=https://github.com/minhhoang140800/Peek/releases
VersionInfoVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\Peek
DisableProgramGroupPage=yes
DisableDirPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.17763
SetupIconFile=..\src\Peek\Assets\peek.ico
UninstallDisplayIcon={app}\peek.exe
UninstallDisplayName=Peek
OutputDir=..\dist
OutputBaseFilename=Peek-Setup
WizardStyle=modern
SolidCompression=yes
Compression=lzma2/max
CloseApplications=yes
CloseApplicationsFilter=peek.exe
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[InstallDelete]
; Peek 0.1.x (Rust + FFmpeg) left many files here; start from a clean folder.
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.json"
Type: filesandordirs; Name: "{app}\licenses"

[Files]
Source: "{#StageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\Peek"; Filename: "{app}\peek.exe"
Name: "{userdesktop}\Peek"; Filename: "{app}\peek.exe"; Tasks: desktopicon

[Run]
; Register Peek with Windows (Default apps, Open with). Does not change defaults.
Filename: "{app}\peek.exe"; Parameters: "--register"; Flags: runhidden waituntilterminated
Filename: "{app}\peek.exe"; Description: "Launch Peek"; Flags: nowait postinstall skipifsilent
; Silent in-app updates pass /RELAUNCH so the app comes back after updating.
Filename: "{app}\peek.exe"; Flags: nowait; Check: ShouldRelaunch

[UninstallRun]
Filename: "{app}\peek.exe"; Parameters: "--unregister"; Flags: runhidden waituntilterminated; RunOnceId: "PeekUnregister"

[Code]
function ShouldRelaunch: Boolean;
var
  I: Integer;
begin
  Result := False;
  if not WizardSilent then Exit;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/RELAUNCH') = 0 then Result := True;
end;
