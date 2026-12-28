; Winstinct Windows Installer (Inno Setup 6)
; Supports both per-user (no UAC needed) and optional per-machine (UAC) installation.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef AppNumericVersion
  #define AppNumericVersion "1.0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\dist\Winstinct"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif
#ifndef OutputBaseFilename
  #define OutputBaseFilename "Winstinct-Setup"
#endif
#ifndef ArchAllowed
  #define ArchAllowed "x64compatible"
#endif
#ifndef Arch64Mode
  #define Arch64Mode "x64compatible"
#endif

[Setup]
AppId={{8F4B2B1E-9A7D-4C2B-9E3A-1D5B7F8C6E42}
AppName=Winstinct
AppVersion={#AppVersion}
AppVerName=Winstinct {#AppVersion}
VersionInfoVersion={#AppNumericVersion}
VersionInfoProductName=Winstinct
VersionInfoCompany=Winstinct Contributors
AppPublisher=Winstinct Contributors
AppPublisherURL=https://github.com/get1024/Winstinct
AppSupportURL=https://github.com/get1024/Winstinct/issues
AppUpdatesURL=https://github.com/get1024/Winstinct/releases
DefaultDirName={autopf}\Winstinct
DefaultGroupName=Winstinct
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir={#OutputDir}
OutputBaseFilename={#OutputBaseFilename}
SetupIconFile=..\src\Winstinct\Assets\Winstinct.ico
UninstallDisplayIcon={app}\Winstinct.exe
UninstallDisplayName=Winstinct
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=commandline dialog
ArchitecturesAllowed={#ArchAllowed}
ArchitecturesInstallIn64BitMode={#Arch64Mode}
MinVersion=10.0.18362
AppMutex=Local\Winstinct.Instance,Local\Spotright.Instance
CloseApplications=force
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "Launch Winstinct automatically when Windows starts"; GroupDescription: "Startup:"

[InstallDelete]
; Clean up legacy Spotright binaries, assets, and shortcuts when upgrading in-place.
Type: files; Name: "{app}\Spotright.exe"
Type: files; Name: "{app}\Spotright.dll"
Type: files; Name: "{app}\Spotright.Core.dll"
Type: files; Name: "{app}\Spotright.deps.json"
Type: files; Name: "{app}\Spotright.runtimeconfig.json"
Type: files; Name: "{app}\Assets\Spotright.ico"
Type: files; Name: "{app}\Assets\Spotright.png"
Type: files; Name: "{autoprograms}\Spotright.lnk"
Type: files; Name: "{autodesktop}\Spotright.lnk"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Winstinct"; Filename: "{app}\Winstinct.exe"
Name: "{autodesktop}\Winstinct"; Filename: "{app}\Winstinct.exe"; Tasks: desktopicon

[Registry]
; Remove stale legacy Spotright login entry so upgrades never auto-launch an old binary.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "Spotright"; Flags: dontcreatekey deletevalue
; Matches Winstinct.Services.LoginItem so Settings and Installer stay in sync.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Winstinct"; ValueData: """{app}\Winstinct.exe"" --background"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\Winstinct.exe"; Description: "{cm:LaunchProgram,Winstinct}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\Winstinct.exe"; Parameters: "--updated"; Flags: nowait runasoriginaluser; Check: ShouldAutoRestart

[Code]
function ShouldAutoRestart: Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
  begin
    if (CompareText(ParamStr(I), '/WINSTINCT_UPDATE') = 0) or
       (CompareText(ParamStr(I), '/SPOTRIGHT_UPDATE') = 0) then
    begin
      Result := True;
      Exit;
    end;
  end;
end;
