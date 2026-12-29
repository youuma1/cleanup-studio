; Cleanup Studio installer script (Inno Setup 6).
; Default install mode is per-user without elevation; interactive users may switch
; to all-users, and silent self-updates reuse the existing mode and folder.

#ifndef AppVersion
  #define AppVersion "2.1.0"
#endif
#ifndef Arch
  #define Arch "x64"
#endif
#ifndef ArchAllowed
  #define ArchAllowed "x64compatible and not arm64"
#endif
#ifndef ArchMode
  #define ArchMode "x64compatible"
#endif
#ifndef PayloadDir
  #define PayloadDir "..\artifacts\installer\payload-x64"
#endif
#ifndef RepoRoot
  #define RepoRoot ".."
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts\installer\output-x64"
#endif

[Setup]
AppId={{8F3D2B9A-7C4E-4E7B-9A2D-6C1E5B4F7A11}
AppName=Cleanup Studio
AppVersion={#AppVersion}
AppVerName=Cleanup Studio {#AppVersion}
AppPublisher=youuma1
AppPublisherURL=https://github.com/youuma1/cleanup-studio
AppSupportURL=https://github.com/youuma1/cleanup-studio/issues
AppUpdatesURL=https://github.com/youuma1/cleanup-studio/releases/latest
DefaultDirName={autopf}\Cleanup Studio
DefaultGroupName=Cleanup Studio
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
ArchitecturesAllowed={#ArchAllowed}
ArchitecturesInstallIn64BitMode={#ArchMode}
MinVersion=10.0
OutputDir={#OutputDir}
OutputBaseFilename=CleanupStudio-{#AppVersion}-Setup-{#Arch}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\Cleanup Studio.exe
UninstallDisplayName=Cleanup Studio
CloseApplications=yes
RestartApplications=no
VersionInfoVersion={#AppVersion}.0
VersionInfoProductVersion={#AppVersion}
VersionInfoProductName=Cleanup Studio
VersionInfoCompany=youuma1
VersionInfoDescription=Cleanup Studio Setup
AllowUNCPath=no
ChangesAssociations=no
SetupLogging=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PayloadDir}\Cleanup Studio.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#RepoRoot}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#RepoRoot}\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#RepoRoot}\packaging\licenses\*.txt"; DestDir: "{app}\packaging\licenses"; Flags: ignoreversion skipifsourcedoesntexist

[Icons]
Name: "{group}\Cleanup Studio"; Filename: "{app}\Cleanup Studio.exe"
Name: "{group}\Uninstall Cleanup Studio"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Cleanup Studio"; Filename: "{app}\Cleanup Studio.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Cleanup Studio.exe"; Description: "{cm:LaunchProgram,Cleanup Studio}"; Flags: nowait postinstall skipifsilent runasoriginaluser
Filename: "{app}\Cleanup Studio.exe"; Flags: nowait runasoriginaluser; Check: RelaunchAfterSilentUpdate

[UninstallDelete]
Type: files; Name: "{app}\install-info.json"
Type: dirifempty; Name: "{app}\packaging\licenses"
Type: dirifempty; Name: "{app}\packaging"

[Code]
const
  AppId = '{8F3D2B9A-7C4E-4E7B-9A2D-6C1E5B4F7A11}';

function RelaunchAfterSilentUpdate: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:CLEANUPRELAUNCH|0}') = '1');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Scope: String;
begin
  if CurStep = ssPostInstall then
  begin
    if IsAdminInstallMode then
      Scope := 'machine'
    else
      Scope := 'user';
    SaveStringToFile(ExpandConstant('{app}\install-info.json'),
      '{"appId":"' + AppId + '","mode":"installer","flavor":"Standalone","arch":"{#Arch}","scope":"' + Scope + '","version":"{#AppVersion}"}',
      False);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Answer: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    if UninstallSilent then
      Answer := IDNO
    else
      Answer := MsgBox('Remove Cleanup Studio settings, history and quarantine?' + #13#10 +
        'Choose No to keep your data for a future installation.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2);
    if Answer = IDYES then
    begin
      DelTree(ExpandConstant('{localappdata}\CleanupStudio.Next'), True, True, True);
      DelTree(ExpandConstant('{localappdata}\CleanupStudio'), True, True, True);
      DelTree(ExpandConstant('{app}\Data'), True, True, True);
    end;
  end;
end;
