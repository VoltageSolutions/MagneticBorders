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

function InitializeSetup: Boolean;
begin
  Result := True;
#if Arch == "x64"
  if IsArm64 then
    Result := SuppressibleMsgBox(CustomMessage('X64OnArm'), mbConfirmation, MB_YESNO, IDYES) = IDYES;
#endif
end;

var
  StartupPreselected: Boolean;

procedure CurPageChanged(CurPageID: Integer);
begin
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
  { Only ever turns the setting on. Leaving the task unchecked never turns an earlier choice off. }
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('startup') then
  begin
    ExtractTemporaryFile('helper.ps1');
    RunHelper(ExpandConstant('{tmp}\helper.ps1'), 'EnableStartup');
  end;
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

  { The running engine wrote this value. With the engine closed, nothing is left to start at sign-in. }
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
