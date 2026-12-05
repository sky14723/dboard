; Inno Setup script for DBoard. Built by CI:
;   iscc /DAppVersion=1.0.0 /DArch=x64 /DSourceDir=..\out\win-x64 /DOutputDir=..\dist /DKoreanIsl=<path> installer\DBoard.iss
; Installs per user (no admin prompt) so the built-in updater can replace files later.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef Arch
  #define Arch "x64"
#endif
#ifndef SourceDir
  #define SourceDir "..\out\win-" + Arch
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif
#ifndef KoreanIsl
  #define KoreanIsl "compiler:Languages\Korean.isl"
#endif

#if Arch == "arm64"
  #define ArchAllowed "arm64"
#else
  #define ArchAllowed "x64compatible"
#endif

[Setup]
AppId={{3E5E4F44-6128-4B78-95AE-54118B473654}
AppName={cm:DisplayName}
AppVerName={cm:DisplayName} {#AppVersion}
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}
AppPublisher=sky14723
AppPublisherURL=https://github.com/sky14723/dboard
AppSupportURL=https://github.com/sky14723/dboard/issues
AppUpdatesURL=https://github.com/sky14723/dboard/releases
DefaultDirName={localappdata}\Programs\DBoard
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
ArchitecturesAllowed={#ArchAllowed}
ArchitecturesInstallIn64BitMode={#ArchAllowed}
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=DBoard-{#AppVersion}-win-{#Arch}-setup
SetupIconFile=..\src\DBoard\Assets\DBoard.ico
UninstallDisplayIcon={app}\DBoard.exe
UninstallDisplayName={cm:DisplayName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
RestartApplications=no

[Languages]
Name: "korean"; MessagesFile: "{#KoreanIsl}"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
korean.DisplayName=DBoard
english.DisplayName=DBoard
korean.UpdateName=DBoard 업데이트
english.UpdateName=DBoard Update

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{cm:DisplayName}"; Filename: "{app}\DBoard.exe"
Name: "{autoprograms}\{cm:UpdateName}"; Filename: "{app}\DBoard.exe"; Parameters: "--update"
Name: "{autodesktop}\{cm:DisplayName}"; Filename: "{app}\DBoard.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\DBoard.exe"; Description: "{cm:LaunchProgram,{cm:DisplayName}}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Close a running DBoard like its tray menu's Exit, so a board with unsaved work can ask first.
Filename: "{app}\DBoard.exe"; Parameters: "--quit"; Flags: runhidden waituntilterminated skipifdoesntexist; RunOnceId: "QuitDBoard"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\.update-backup"
Type: filesandordirs; Name: "{localappdata}\DBoard\updates"

[Code]
// Before files are replaced, ask a running DBoard to exit like its tray menu's Exit. Boards with unsaved
// work can still ask first; anything left is closed by Restart Manager (CloseApplications=force).
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Exe: String;
  Code: Integer;
begin
  Result := '';
  Exe := ExpandConstant('{app}\DBoard.exe');
  if FileExists(Exe) then
  begin
    if Exec(Exe, '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code) then
      Sleep(1500);
  end;
end;
