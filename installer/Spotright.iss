; Spotright Windows Installer (Inno Setup 6)
; Supports both per-user (no UAC needed) and optional per-machine (UAC) installation.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef AppNumericVersion
  #define AppNumericVersion "1.0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\dist\Spotright"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif
#ifndef OutputBaseFilename
  #define OutputBaseFilename "Spotright-Setup"
#endif
#ifndef ArchAllowed
  #define ArchAllowed "x64compatible"
#endif
#ifndef Arch64Mode
  #define Arch64Mode "x64compatible"
#endif

[Setup]
AppId={{8F4B2B1E-9A7D-4C2B-9E3A-1D5B7F8C6E42}
AppName=Spotright
AppVersion={#AppVersion}
AppVerName=Spotright {#AppVersion}
VersionInfoVersion={#AppNumericVersion}
VersionInfoProductName=Spotright
VersionInfoCompany=Spotright Contributors
AppPublisher=Spotright Contributors
AppPublisherURL=https://github.com/get1024/Spotright
AppSupportURL=https://github.com/get1024/Spotright/issues
AppUpdatesURL=https://github.com/get1024/Spotright/releases
DefaultDirName={autopf}\Spotright
DefaultGroupName=Spotright
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir={#OutputDir}
OutputBaseFilename={#OutputBaseFilename}
SetupIconFile=..\src\Spotright\Assets\Spotright.ico
UninstallDisplayIcon={app}\Spotright.exe
UninstallDisplayName=Spotright
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed={#ArchAllowed}
ArchitecturesInstallIn64BitMode={#Arch64Mode}
MinVersion=10.0.18362
AppMutex=Local\Spotright.Instance
CloseApplications=force
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "Launch Spotright automatically when Windows starts"; GroupDescription: "Startup:"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Spotright"; Filename: "{app}\Spotright.exe"
Name: "{autodesktop}\Spotright"; Filename: "{app}\Spotright.exe"; Tasks: desktopicon

[Registry]
; Matches Spotright.Services.LoginItem so Settings and Installer stay in sync.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Spotright"; ValueData: """{app}\Spotright.exe"" --background"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\Spotright.exe"; Description: "{cm:LaunchProgram,Spotright}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\Spotright.exe"; Parameters: "--updated"; Flags: nowait runasoriginaluser; Check: ShouldAutoRestart

[Code]
function ShouldAutoRestart: Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
  begin
    if CompareText(ParamStr(I), '/SPOTRIGHT_UPDATE') = 0 then
    begin
      Result := True;
      Exit;
    end;
  end;
end;
