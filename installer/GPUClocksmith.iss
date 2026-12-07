; GPU Clocksmith installer (Inno Setup 6)
; Built by build.bat after "dotnet publish" has filled ..\publish

#define AppName "GPU Clocksmith"
#ifndef AppVersion
  ; Same source as the app: version.txt next to GPUClocksmith.csproj.
  #define VersionFile FileOpen(ExtractFilePath(RemoveBackslash(SourcePath)) + "version.txt")
  #define AppVersion Trim(FileRead(VersionFile))
  #expr FileClose(VersionFile)
#endif
#define AppExe "GPUClocksmith.exe"
; Never change this GUID: it is how a new installer recognises an existing install.
; (New in 1.6.0 with the rename from GPTuner. GPTuner installs, under the old GUID, are found by name and
; removed in PrepareToInstall below.)
#define AppGuid "A0B4F9CF-F70F-4AE2-8F68-DF0017D42505"

[Setup]
AppId={{{#AppGuid}}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
DefaultDirName={autopf}\{#AppName}
DisableDirPage=auto
DisableProgramGroupPage=auto
UsePreviousAppDir=yes
UsePreviousTasks=yes
VersionInfoVersion={#AppVersion}
DefaultGroupName={#AppName}
AllowNoIcons=yes
; GPU Clocksmith itself runs as administrator, so it is installed for all users.
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
; Setup closes the running app before replacing it, and reopens it after an update.
AppMutex=GpuClocksmith.SingleInstance,GPTuner.SingleInstance
CloseApplications=force
RestartApplications=yes
SetupIconFile=..\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
; Tells Explorer to refresh icons after install, so shortcuts pick up the app icon straight away.
ChangesAssociations=yes
Compression=lzma2/max
SolidCompression=yes
#ifdef Sign
; Signing: build.bat passes /DSign and /Ssigncmd=... when sign.local.bat exists (see SIGNING.md).
; The installer and its uninstaller are both signed.
SignTool=signcmd
SignedUninstaller=yes
#endif
OutputDir=..\dist
OutputBaseFilename=GPU-Clocksmith-Setup-{#AppVersion}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon";   Description: "Create a &desktop shortcut";    GroupDescription: "Shortcuts:"
Name: "startmenuicon"; Description: "Create a &Start menu shortcut"; GroupDescription: "Shortcuts:"
Name: "startup";       Description: "Start {#AppName} when I sign in (in the tray)"; GroupDescription: "Startup:"; Flags: unchecked
; PawnIO (GPL-2.0, by namazso) is the driver LibreHardwareMonitor uses for CPU and motherboard sensors and fan
; headers. It is not bundled: when ticked, its official setup is downloaded from its GitHub release and run.
Name: "pawnio";        Description: "Install the PawnIO driver for CPU and motherboard sensors and case fan control (downloads its official setup from GitHub)"; GroupDescription: "Hardware access:"; Check: not PawnIOInstalled

[InstallDelete]
; Clear the old UI files on update so nothing stale is left behind. Settings live in %AppData% and are kept.
Type: filesandordirs; Name: "{app}\wwwroot"
; Shortcuts older per-user installs made. This installer makes its own (all users) when asked, so these
; would only be duplicates or point at a removed copy. GPU Clocksmith also removes any shortcut whose target is gone.
Type: files; Name: "{userdesktop}\GPU Clocksmith.lnk"
Type: files; Name: "{userstartup}\GPU Clocksmith.lnk"
Type: filesandordirs; Name: "{userprograms}\GPU Clocksmith"
; The same, from when the app was called GPTuner.
Type: files; Name: "{userdesktop}\GPTuner.lnk"
Type: files; Name: "{userstartup}\GPTuner.lnk"
Type: filesandordirs; Name: "{userprograms}\GPTuner"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; Licence and third-party notices (MPL-2.0 and LGPL-2.1 components are named there, with links to their source).
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}";           Filename: "{app}\{#AppExe}"; IconFilename: "{app}\{#AppExe}"; IconIndex: 0; Tasks: startmenuicon
Name: "{group}\Uninstall {#AppName}"; Filename: "{uninstallexe}"; Tasks: startmenuicon
Name: "{autodesktop}\{#AppName}";     Filename: "{app}\{#AppExe}"; IconFilename: "{app}\{#AppExe}"; IconIndex: 0; Tasks: desktopicon

[Run]
; Creates the same sign-in task as the app's own "Start with Windows" setting.
Filename: "{app}\{#AppExe}"; Parameters: "--register-startup"; Flags: runhidden waituntilterminated; Tasks: startup
; GPTuner's sign-in task was on before the upgrade: keep start-with-Windows on under the new name.
Filename: "{app}\{#AppExe}"; Parameters: "--register-startup"; Flags: runhidden waituntilterminated; Tasks: not startup; Check: HadOldTask
Filename: "{app}\{#AppExe}"; Description: "Launch {#AppName} now"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /F /TN ""GPU Clocksmith"""; Flags: runhidden; RunOnceId: "RemoveStartupTask"

[Code]
function InitializeSetup: Boolean;
var
  Installed: String;
begin
  Result := True;
  if RegQueryStringValue(HKLM, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{#AppGuid}}_is1', 'DisplayVersion', Installed) then
  begin
    if (Installed = '{#AppVersion}') and (not WizardSilent) then
      Result := MsgBox('{#AppName} {#AppVersion} is already installed. Reinstall it?', mbConfirmation, MB_YESNO) = IDYES;
  end;
end;

// ---------- Older installs ----------
// Earlier builds may have been installed differently (another installer ID, per-user, MSI), and before
// 1.6.0 the app was called GPTuner. Before installing, each old install is uninstalled silently. Settings
// in %AppData%\GPU Clocksmith and %AppData%\GPTuner are backed up first and put back if an old uninstaller
// removed them; on its first start the app copies %AppData%\GPTuner into its own folder and imports
// settings from any other old location.

const
  OurKey = '{{#AppGuid}}_is1';

function SettingsFile: String;
begin
  Result := ExpandConstant('{userappdata}\GPU Clocksmith\settings.json');
end;

function OldSettingsFile: String;
begin
  Result := ExpandConstant('{userappdata}\GPTuner\settings.json');
end;

function OldBackupFile: String;
begin
  Result := ExpandConstant('{userappdata}\GPTuner\settings.before-{#AppVersion}.json');
end;

var
  OldTask: Boolean;

// True when GPTuner's sign-in task existed before its uninstaller removed it.
function HadOldTask: Boolean;
begin
  Result := OldTask;
end;

function BackupFile: String;
begin
  Result := ExpandConstant('{userappdata}\GPU Clocksmith\settings.before-{#AppVersion}.json');
end;

// "C:\x\unins000.exe" -> silent switches for Inno; MsiExec /I{...} -> MsiExec /X{...} /qn.
function SilentCommand(Cmd: String): String;
var
  U: String;
begin
  U := Uppercase(Cmd);
  if Pos('MSIEXEC', U) > 0 then
  begin
    StringChangeEx(Cmd, '/I{', '/X{', True);
    StringChangeEx(Cmd, '/i{', '/X{', True);
    Result := Cmd + ' /qn /norestart';
  end
  else
    Result := Cmd + ' /VERYSILENT /SUPPRESSMSGBOXES /NORESTART';
end;

procedure RemoveOldInstallsIn(Root: Integer; Path: String);
var
  Keys: TArrayOfString;
  I, Code: Integer;
  Name, Cmd, Quiet, Dir: String;
begin
  if not RegGetSubkeyNames(Root, Path, Keys) then exit;
  for I := 0 to GetArrayLength(Keys) - 1 do
  begin
    if CompareText(Keys[I], OurKey) = 0 then continue;
    if not RegQueryStringValue(Root, Path + '\' + Keys[I], 'DisplayName', Name) then continue;
    if (Pos('GPTUNER', Uppercase(Name)) <> 1) and (Pos('GPU CLOCKSMITH', Uppercase(Name)) <> 1) then continue;

    Dir := '';
    RegQueryStringValue(Root, Path + '\' + Keys[I], 'InstallLocation', Dir);
    Cmd := '';
    if RegQueryStringValue(Root, Path + '\' + Keys[I], 'QuietUninstallString', Quiet) and (Quiet <> '') then
      Cmd := Quiet
    else if RegQueryStringValue(Root, Path + '\' + Keys[I], 'UninstallString', Cmd) and (Cmd <> '') then
      Cmd := SilentCommand(Cmd);
    if Cmd <> '' then
    begin
      Log('Removing older install "' + Name + '": ' + Cmd);
      Exec(ExpandConstant('{cmd}'), '/S /C "' + Cmd + '"', '', SW_HIDE, ewWaitUntilTerminated, Code);
    end;
    // Whatever an old uninstaller left behind, unless it's where this install goes.
    Dir := RemoveBackslash(Dir);
    if (Dir <> '') and DirExists(Dir) and (CompareText(Dir, RemoveBackslash(WizardDirValue)) <> 0)
       and (FileExists(Dir + '\GPUClocksmith.exe') or FileExists(Dir + '\GPTuner.exe')) then
      DelTree(Dir, True, True, True);
    // An uninstaller that didn't clean up its own entry would be found again next time.
    RegDeleteKeyIncludingSubkeys(Root, Path + '\' + Keys[I]);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Result := '';
  if FileExists(SettingsFile) then
    FileCopy(SettingsFile, BackupFile, False);
  if FileExists(OldSettingsFile) then
    FileCopy(OldSettingsFile, OldBackupFile, False);
  Exec(ExpandConstant('{sys}\schtasks.exe'), '/Query /TN "GPTuner"', '', SW_HIDE, ewWaitUntilTerminated, Code);
  OldTask := (Code = 0);

  RemoveOldInstallsIn(HKLM64, 'Software\Microsoft\Windows\CurrentVersion\Uninstall');
  RemoveOldInstallsIn(HKLM32, 'Software\Microsoft\Windows\CurrentVersion\Uninstall');
  RemoveOldInstallsIn(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall');

  // A per-user copy that was never registered as an install.
  if DirExists(ExpandConstant('{localappdata}\Programs\GPU Clocksmith')) and
     FileExists(ExpandConstant('{localappdata}\Programs\GPU Clocksmith\GPUClocksmith.exe')) and
     (CompareText(ExpandConstant('{localappdata}\Programs\GPU Clocksmith'), RemoveBackslash(WizardDirValue)) <> 0) then
  begin
    // Keep its settings for GPU Clocksmith to import, remove the program.
    if FileExists(ExpandConstant('{localappdata}\Programs\GPU Clocksmith\settings.json')) and not FileExists(SettingsFile) then
    begin
      ForceDirectories(ExpandConstant('{userappdata}\GPU Clocksmith'));
      FileCopy(ExpandConstant('{localappdata}\Programs\GPU Clocksmith\settings.json'), SettingsFile, True);
    end;
    DelTree(ExpandConstant('{localappdata}\Programs\GPU Clocksmith'), True, True, True);
  end;

  // An old uninstaller that deleted the settings: put them back.
  if FileExists(BackupFile) then
  begin
    if not FileExists(SettingsFile) then
    begin
      ForceDirectories(ExpandConstant('{userappdata}\GPU Clocksmith'));
      FileCopy(BackupFile, SettingsFile, True);
      Log('Restored settings from ' + BackupFile);
    end;
    DeleteFile(BackupFile);
  end;
  if FileExists(OldBackupFile) then
  begin
    if not FileExists(OldSettingsFile) then
    begin
      ForceDirectories(ExpandConstant('{userappdata}\GPTuner'));
      FileCopy(OldBackupFile, OldSettingsFile, True);
      Log('Restored GPTuner settings from ' + OldBackupFile);
    end;
    DeleteFile(OldBackupFile);
  end;
  // In case an old uninstaller left GPTuner's sign-in task behind.
  if OldTask then
    Exec(ExpandConstant('{sys}\schtasks.exe'), '/Delete /F /TN "GPTuner"', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

// The WebView2 runtime draws the app's window. Windows 11 has it built in; warn on Windows 10 if missing.
function WebView2Installed: Boolean;
var
  Version: String;
begin
  Result :=
    RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version) or
    RegQueryStringValue(HKLM, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version) or
    RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version);
  if Result then Result := (Version <> '') and (Version <> '0.0.0.0');
end;

// LibreHardwareMonitor checks the same uninstall entry.
function PawnIOInstalled: Boolean;
begin
  Result := RegKeyExists(HKLM64, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO') or
            RegKeyExists(HKLM32, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO');
end;

procedure InstallPawnIO;
var
  Code: Integer;
begin
  try
    DownloadTemporaryFile('https://github.com/namazso/PawnIO.Setup/releases/latest/download/PawnIO_setup.exe', 'PawnIO_setup.exe', '', nil);
    if not Exec(ExpandConstant('{tmp}\PawnIO_setup.exe'), '-install', '', SW_SHOW, ewWaitUntilTerminated, Code) then
      Log('PawnIO setup could not be started');
  except
    Log('PawnIO download failed: ' + GetExceptionMessage);
    if not WizardSilent then
      MsgBox('PawnIO could not be downloaded. GPU Clocksmith works without it, but CPU and motherboard sensors and case fan control need it.' + #13#10 +
             'You can install it later from pawnio.eu (GPU Clocksmith links to it on its Sensors and Case fans pages).',
             mbInformation, MB_OK);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('pawnio') and (not PawnIOInstalled) then
    InstallPawnIO;
  if (CurStep = ssPostInstall) and (not WebView2Installed) and (not WizardSilent) then
    MsgBox('GPU Clocksmith needs the Microsoft Edge WebView2 Runtime, which was not found.' + #13#10 +
           'Download the "Evergreen Bootstrapper" from Microsoft''s WebView2 page and run it.',
           mbInformation, MB_OK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    if MsgBox('Also delete your GPU Clocksmith settings (profiles, fan curve, overlay)?',
              mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      DelTree(ExpandConstant('{userappdata}\GPU Clocksmith'), True, True, True);
  end;
end;
