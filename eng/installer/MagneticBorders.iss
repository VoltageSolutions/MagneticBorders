; Magnetic Borders installer, built with Inno Setup 7 by .github/scripts/installer.ps1, which defines:
;   AppVersion      display version, for example 0.6.0 or 0.6.0-pr12-abc1234
;   NumericVersion  four-part file version, for example 0.6.0.0
;   Arch            x64 or arm64
;   StageDir        the staged build: MagneticBorders.exe, settings\, LICENSE (the layout of a release zip)
;   OutputDir       where the setup exe is written
; Spec: docs/spec/installer.md.

#ifndef AppVersion
  #error AppVersion is not defined. Build with .github/scripts/installer.ps1.
#endif
#ifndef NumericVersion
  #error NumericVersion is not defined. Build with .github/scripts/installer.ps1.
#endif
#ifndef Arch
  #error Arch is not defined. Build with .github/scripts/installer.ps1.
#endif
#ifndef StageDir
  #error StageDir is not defined. Build with .github/scripts/installer.ps1.
#endif
#ifndef OutputDir
  #define OutputDir "."
#endif

#define AppName "Magnetic Borders"
#define AppExe "MagneticBorders.exe"
#define SettingsExe "MagneticBorders.Settings.exe"
#define Publisher "Voltage Solutions"
#define DocsURL "https://VoltageSolutions.github.io/MagneticBorders"
#define RepoURL "https://github.com/VoltageSolutions/MagneticBorders"

[Setup]
; Never change AppId: it ties an upgrade and the uninstaller to the earlier install.
AppId={{CCBF5D12-4F34-4F27-84AD-BED380248A79}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#Publisher}
AppPublisherURL={#DocsURL}
AppSupportURL={#RepoURL}/issues
AppUpdatesURL={#RepoURL}/releases
AppCopyright=Copyright (c) 2026 Voltage Solutions
VersionInfoVersion={#NumericVersion}
VersionInfoCompany={#Publisher}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} Setup

; Per user: no administrator prompt. The program shares %LOCALAPPDATA%\MagneticBorders with the settings and logs.
; The uninstaller removes only the files it installed, so settings and logs stay.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\MagneticBorders
DisableProgramGroupPage=yes
DisableWelcomePage=yes
DisableReadyPage=yes
UsePreviousAppDir=yes
; Windows App SDK 1.x runs on Windows 10 version 1809 and later.
MinVersion=10.0.17763

#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
; x64compatible also lets the x64 build install on Windows on Arm, where InitializeSetup recommends the Arm64 build.
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif

; The license shows on an information page: no accept buttons, only Next (see [Messages]).
InfoBeforeFile={#StageDir}\LICENSE
SetupIconFile=..\..\src\common\assets\icon.ico
UninstallDisplayIcon={app}\{#AppExe}
; Apps & features shows the version on its own line, so the name stays plain.
UninstallDisplayName={#AppName}
WizardStyle=modern
; The installer closes the apps itself (installer-helper.ps1), so Restart Manager has nothing left to do.
CloseApplications=no
RestartApplications=no

OutputDir={#OutputDir}
OutputBaseFilename=MagneticBorders-{#AppVersion}-{#Arch}-setup
Compression=lzma2/max
SolidCompression=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
WizardInfoBefore=License
InfoBeforeLabel=Please read the license agreement.
InfoBeforeClickLabel=By installing {#AppName}, you accept the terms of this agreement. Click Next to continue.

[CustomMessages]
english.TaskStartup=Start {#AppName} when I sign in to Windows
english.TaskDesktopIcon=Create a &desktop shortcut
english.GroupStartup=Startup:
english.GroupShortcuts=Shortcuts:
english.IconSettings={#AppName} Settings
english.LaunchApp=Launch {#AppName}
english.X64OnArm=This installer is the x64 build. This PC has an Arm processor, where the x64 build runs through emulation.%n%nFor the best performance, cancel and download the Arm64 installer (MagneticBorders-<version>-arm64-setup.exe) from the releases page instead.%n%nInstall the x64 build anyway?
english.NoteUpgrade=Version %1 of {#AppName} is installed. Setup will upgrade it to version %2.
english.NoteSame=Version %1 of {#AppName} is installed. Setup will overwrite it with version %2, which has the same release number.
english.NoteDowngrade=Version %1 of {#AppName} is installed. Setup will replace it with the older version %2.
english.ConfirmDowngrade=A newer version of {#AppName} is already installed (version %1). This installer is an older version (%2).%n%nInstalling it replaces the newer version with the older one. Install anyway?
english.RemoveData=Also remove your Magnetic Borders settings and logs?%n%nThey are in the MagneticBorders folder inside your local application data folder. Choose No to keep them for a later install.

[Tasks]
Name: "startup"; Description: "{cm:TaskStartup}"; GroupDescription: "{cm:GroupStartup}"; Flags: unchecked
Name: "desktopicon"; Description: "{cm:TaskDesktopIcon}"; GroupDescription: "{cm:GroupShortcuts}"; Flags: unchecked

[InstallDelete]
; The settings app folder is replaced as a whole, so files an older version had and this one does not are removed.
Type: filesandordirs; Name: "{app}\settings"

[Files]
Source: "{#StageDir}\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\settings\*"; DestDir: "{app}\settings"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#StageDir}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
; Install-time copy, extracted to the temporary folder, and the copy the uninstaller uses.
Source: "helper.ps1"; Flags: dontcopy
Source: "helper.ps1"; DestDir: "{app}"; DestName: "installer-helper.ps1"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autoprograms}\{cm:IconSettings}"; Filename: "{app}\settings\{#SettingsExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  RunValue = 'MagneticBorders';
  { The uninstall entry of an earlier install: AppId plus _is1. Keep the GUID the same as AppId. }
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{CCBF5D12-4F34-4F27-84AD-BED380248A79}_is1';

function PowerShellExe: String;
begin
  Result := ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe');
end;

{ Runs installer-helper.ps1 with an action and waits. A failure is logged and ignored: the install goes on. }
procedure RunHelper(const ScriptPath, Action: String);
var
  ResultCode: Integer;
begin
  if not Exec(PowerShellExe,
      '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + ScriptPath + '" -Action ' + Action,
      '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Log('Could not start PowerShell for the helper action ' + Action + '.')
  else
    Log('Helper action ' + Action + ' finished with code ' + IntToStr(ResultCode) + '.');
end;

function HasSwitch(const Name: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), Name) = 0 then
      Result := True;
end;

{ Takes the leading number of S, and the dot after it, off S. Returns -1 when S does not start with a number. }
function NextNumber(var S: String): Integer;
var
  I: Integer;
begin
  I := 1;
  while (I <= Length(S)) and (S[I] >= '0') and (S[I] <= '9') do
    I := I + 1;
  Result := StrToIntDef(Copy(S, 1, I - 1), -1);
  Delete(S, 1, I - 1);
  if (Length(S) > 0) and (S[1] = '.') then
    Delete(S, 1, 1);
end;

{ Reads the leading major.minor.patch of a version such as 0.6.0 or 0.6.0-pr42-f3ec319. }
function ParseVersion(S: String; var Major, Minor, Patch: Integer): Boolean;
begin
  Major := NextNumber(S);
  Minor := NextNumber(S);
  Patch := NextNumber(S);
  Result := (Major >= 0) and (Minor >= 0) and (Patch >= 0);
end;

function CompareInts(A, B: Integer): Integer;
begin
  if A < B then
    Result := -1
  else if A > B then
    Result := 1
  else
    Result := 0;
end;

{ Compares the incoming version with the installed one on major.minor.patch only, so two builds of one release are
  the same. Returns 1 for an upgrade, 0 for the same release, -1 for a downgrade, and 2 when either is unreadable. }
function CompareToInstalled(const Installed, Incoming: String): Integer;
var
  A1, A2, A3, B1, B2, B3: Integer;
begin
  Result := 2;
  if not (ParseVersion(Installed, A1, A2, A3) and ParseVersion(Incoming, B1, B2, B3)) then
    Exit;
  Result := CompareInts(B1, A1);
  if Result = 0 then
    Result := CompareInts(B2, A2);
  if Result = 0 then
    Result := CompareInts(B3, A3);
end;

var
  InstalledVersion: String;
  VersionOrder: Integer;

function InitializeSetup: Boolean;
begin
  Result := True;
#if Arch == "x64"
  if IsArm64 then
    Result := SuppressibleMsgBox(CustomMessage('X64OnArm'), mbConfirmation, MB_YESNO, IDYES) = IDYES;
  if not Result then
    Exit;
#endif

  VersionOrder := 2;
  if RegQueryStringValue(HKEY_CURRENT_USER, UninstallKey, 'DisplayVersion', InstalledVersion) then
  begin
    VersionOrder := CompareToInstalled(InstalledVersion, '{#AppVersion}');
    Log('Version check: installed ' + InstalledVersion + ', installing {#AppVersion}, order ' + IntToStr(VersionOrder));
    { A downgrade needs a yes. A silent install continues only with /ALLOWDOWNGRADE. }
    if (VersionOrder = -1) and not HasSwitch('/ALLOWDOWNGRADE') then
      Result := SuppressibleMsgBox(FmtMessage(CustomMessage('ConfirmDowngrade'), [InstalledVersion, '{#AppVersion}']),
        mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES;
  end;
end;

var
  StartupPreselected: Boolean;

procedure CurPageChanged(CurPageID: Integer);
begin
  { The first page says what Setup is about to do to an earlier install. }
  if CurPageID = wpInfoBefore then
  begin
    if VersionOrder = 1 then
      WizardForm.PageDescriptionLabel.Caption := FmtMessage(CustomMessage('NoteUpgrade'), [InstalledVersion, '{#AppVersion}'])
    else if VersionOrder = 0 then
      WizardForm.PageDescriptionLabel.Caption := FmtMessage(CustomMessage('NoteSame'), [InstalledVersion, '{#AppVersion}'])
    else if VersionOrder = -1 then
      WizardForm.PageDescriptionLabel.Caption := FmtMessage(CustomMessage('NoteDowngrade'), [InstalledVersion, '{#AppVersion}']);
  end;

  { An upgrade keeps the startup choice the user made earlier. }
  if (CurPageID = wpSelectTasks) and not StartupPreselected then
  begin
    StartupPreselected := True;
    if RegValueExists(HKEY_CURRENT_USER, RunKey, RunValue) then
      WizardSelectTasks('startup');
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  ExtractTemporaryFile('helper.ps1');
  RunHelper(ExpandConstant('{tmp}\helper.ps1'), 'Stop');
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  { The Run entry is the only record of start at login (INST-018). The task only ever turns it on: leaving the task
    unchecked never turns an earlier choice off. settings.json is not touched. }
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('startup') then
    if not RegWriteStringValue(HKEY_CURRENT_USER, RunKey, RunValue, '"' + ExpandConstant('{app}\{#AppExe}') + '"') then
      Log('Could not write the startup entry.');
end;

function InitializeUninstall: Boolean;
begin
  Result := True;
  RunHelper(ExpandConstant('{app}\installer-helper.ps1'), 'Stop');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
  Purge: Boolean;
begin
  if CurUninstallStep <> usPostUninstall then
    Exit;

  { The installer or the settings app wrote this value. With the program removed, nothing is left to start at sign-in. }
  RegDeleteValue(HKEY_CURRENT_USER, RunKey, RunValue);

  DataDir := ExpandConstant('{localappdata}\MagneticBorders');
  if not DirExists(DataDir) then
    Exit;

  { Settings and logs stay unless the user says otherwise. Silent uninstalls keep them unless /PURGEDATA is given. }
  if UninstallSilent then
    Purge := HasSwitch('/PURGEDATA')
  else
    Purge := MsgBox(CustomMessage('RemoveData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;

  if Purge then
    DelTree(DataDir, True, True, True);
end;
