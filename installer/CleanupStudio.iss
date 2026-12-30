; Cleanup Studio installer script (Inno Setup 6.7.1).
; Default install mode is per-user without elevation; interactive users may switch
; to all-users, and silent self-updates reuse the existing mode and folder.

#ifndef AppVersion
  #define AppVersion "2.4.0"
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
WizardStyle=modern dynamic
SetupIconFile={#RepoRoot}\assets\app.ico
WizardImageFile={#RepoRoot}\installer\wizard-light.png
WizardImageFileDynamicDark={#RepoRoot}\installer\wizard-dark.png
WizardSmallImageFile={#RepoRoot}\installer\wizard-small-light.png
WizardSmallImageFileDynamicDark={#RepoRoot}\installer\wizard-small-dark.png
WizardImageBackColor=none
WizardSmallImageBackColor=none
ShowLanguageDialog=auto
UninstallDisplayIcon={app}\Cleanup Studio.exe,0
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
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "french"; MessagesFile: "compiler:Languages\French.isl"
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "czech"; MessagesFile: "compiler:Languages\Czech.isl"
#if FileExists(CompilerPath + "Languages\ChineseSimplified.isl")
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
#endif

[CustomMessages]
english.UninstallShortcut=Uninstall Cleanup Studio
english.RemoveUserData=Remove Cleanup Studio settings, history and quarantine?%nChoose No to keep your data for a future installation.
russian.UninstallShortcut=Удалить Cleanup Studio
russian.RemoveUserData=Удалить настройки, историю и корзину приложения Cleanup Studio?%nВыберите «Нет», чтобы сохранить данные для будущей установки.
german.UninstallShortcut=Cleanup Studio deinstallieren
german.RemoveUserData=Einstellungen, Verlauf und Quarantäne von Cleanup Studio entfernen?%nWählen Sie „Nein“, um Ihre Daten für eine spätere Installation zu behalten.
spanish.UninstallShortcut=Desinstalar Cleanup Studio
spanish.RemoveUserData=¿Eliminar la configuración, el historial y la cuarentena de Cleanup Studio?%nElija No para conservar sus datos para una futura instalación.
french.UninstallShortcut=Désinstaller Cleanup Studio
french.RemoveUserData=Supprimer les paramètres, l’historique et la quarantaine de Cleanup Studio ?%nChoisissez Non pour conserver vos données pour une installation ultérieure.
japanese.UninstallShortcut=Cleanup Studio をアンインストール
japanese.RemoveUserData=Cleanup Studio の設定、履歴、隔離データを削除しますか？%n今後のインストールのためにデータを残す場合は「いいえ」を選択してください。
brazilianportuguese.UninstallShortcut=Desinstalar o Cleanup Studio
brazilianportuguese.RemoveUserData=Remover as configurações, o histórico e a quarentena do Cleanup Studio?%nEscolha Não para manter seus dados para uma instalação futura.
czech.UninstallShortcut=Odinstalovat Cleanup Studio
czech.RemoveUserData=Odebrat nastavení, historii a karanténu aplikace Cleanup Studio?%nZvolte Ne, pokud chcete data zachovat pro příští instalaci.
#if FileExists(CompilerPath + "Languages\ChineseSimplified.isl")
chinesesimplified.UninstallShortcut=卸载 Cleanup Studio
chinesesimplified.RemoveUserData=是否删除 Cleanup Studio 的设置、历史记录和隔离区数据？%n选择“否”以保留数据供日后重新安装使用。
#endif

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PayloadDir}\Cleanup Studio.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#RepoRoot}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#RepoRoot}\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#RepoRoot}\packaging\licenses\*.txt"; DestDir: "{app}\packaging\licenses"; Flags: ignoreversion

[Icons]
Name: "{group}\Cleanup Studio"; Filename: "{app}\Cleanup Studio.exe"; IconFilename: "{app}\Cleanup Studio.exe"; AppUserModelID: "youuma1.CleanupStudio"
Name: "{group}\{cm:UninstallShortcut}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Cleanup Studio"; Filename: "{app}\Cleanup Studio.exe"; IconFilename: "{app}\Cleanup Studio.exe"; AppUserModelID: "youuma1.CleanupStudio"; Tasks: desktopicon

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
  if CurUninstallStep = usPostUninstall then
  begin
    if UninstallSilent then
      Answer := IDNO
    else
      Answer := MsgBox(CustomMessage('RemoveUserData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2);
    if Answer = IDYES then
    begin
      DelTree(ExpandConstant('{localappdata}\CleanupStudio.Next'), True, True, True);
      DelTree(ExpandConstant('{localappdata}\CleanupStudio'), True, True, True);
      DelTree(ExpandConstant('{app}\Data'), True, True, True);
    end;
  end;
end;
