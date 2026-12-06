; GPTuner installer (Inno Setup 6)
; Built by build.bat after "dotnet publish" has filled ..\publish

#define AppName "GPTuner"
#ifndef AppVersion
  ; Same source as the app: version.txt next to GPTuner.csproj.
  #define VersionFile FileOpen(ExtractFilePath(RemoveBackslash(SourcePath)) + "version.txt")
  #define AppVersion Trim(FileRead(VersionFile))
  #expr FileClose(VersionFile)
#endif
#define AppExe "GPTuner.exe"
; Never change this GUID: it is how a new installer recognises an existing install.
#define AppGuid "5AF9DA4E-7C95-4240-A2E9-D1EBAF969F97"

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
; GPTuner itself runs as administrator, so it is installed for all users.
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
; Setup closes the running app before replacing it, and reopens it after an update.
AppMutex=GPTuner.SingleInstance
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
OutputBaseFilename=GPTuner-Setup-{#AppVersion}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon";   Description: "Create a &desktop shortcut";    GroupDescription: "Shortcuts:"
Name: "startmenuicon"; Description: "Create a &Start menu shortcut"; GroupDescription: "Shortcuts:"
Name: "startup";       Description: "Start {#AppName} when I sign in (in the tray)"; GroupDescription: "Startup:"; Flags: unchecked

[InstallDelete]
; Clear the old UI files on update so nothing stale is left behind. Settings live in %AppData% and are kept.
Type: filesandordirs; Name: "{app}\wwwroot"
; Shortcuts older per-user installs made. This installer makes its own (all users) when asked, so these
; would only be duplicates or point at a removed copy. GPTuner also removes any shortcut whose target is gone.
Type: files; Name: "{userdesktop}\GPTuner.lnk"
Type: files; Name: "{userstartup}\GPTuner.lnk"
Type: filesandordirs; Name: "{userprograms}\GPTuner"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}";           Filename: "{app}\{#AppExe}"; IconFilename: "{app}\{#AppExe}"; IconIndex: 0; Tasks: startmenuicon
Name: "{group}\Uninstall {#AppName}"; Filename: "{uninstallexe}"; Tasks: startmenuicon
Name: "{autodesktop}\{#AppName}";     Filename: "{app}\{#AppExe}"; IconFilename: "{app}\{#AppExe}"; IconIndex: 0; Tasks: desktopicon

[Run]
; Creates the same sign-in task as the app's own "Start with Windows" setting.
Filename: "{app}\{#AppExe}"; Parameters: "--register-startup"; Flags: runhidden waituntilterminated; Tasks: startup
Filename: "{app}\{#AppExe}"; Description: "Launch {#AppName} now"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /F /TN ""GPTuner"""; Flags: runhidden; RunOnceId: "RemoveStartupTask"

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
// Earlier GPTuner builds may have been installed differently (another installer ID, per-user, MSI).
// Before installing, each one is uninstalled silently. Settings in %AppData%\GPTuner are backed up
// first and put back if an old uninstaller removed them; GPTuner itself then imports settings from any
// other old location on its first start.

const
  OurKey = '{{#AppGuid}}_is1';

function SettingsFile: String;
begin
  Result := ExpandConstant('{userappdata}\GPTuner\settings.json');
end;

function BackupFile: String;
begin
  Result := ExpandConstant('{userappdata}\GPTuner\settings.before-{#AppVersion}.json');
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
    if Pos('GPTUNER', Uppercase(Name)) <> 1 then continue;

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
       and FileExists(Dir + '\GPTuner.exe') then
      DelTree(Dir, True, True, True);
    // An uninstaller that didn't clean up its own entry would be found again next time.
    RegDeleteKeyIncludingSubkeys(Root, Path + '\' + Keys[I]);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if FileExists(SettingsFile) then
    FileCopy(SettingsFile, BackupFile, False);

  RemoveOldInstallsIn(HKLM64, 'Software\Microsoft\Windows\CurrentVersion\Uninstall');
  RemoveOldInstallsIn(HKLM32, 'Software\Microsoft\Windows\CurrentVersion\Uninstall');
  RemoveOldInstallsIn(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall');

  // A per-user copy that was never registered as an install.
  if DirExists(ExpandConstant('{localappdata}\Programs\GPTuner')) and
     FileExists(ExpandConstant('{localappdata}\Programs\GPTuner\GPTuner.exe')) and
     (CompareText(ExpandConstant('{localappdata}\Programs\GPTuner'), RemoveBackslash(WizardDirValue)) <> 0) then
  begin
    // Keep its settings for GPTuner to import, remove the program.
    if FileExists(ExpandConstant('{localappdata}\Programs\GPTuner\settings.json')) and not FileExists(SettingsFile) then
    begin
      ForceDirectories(ExpandConstant('{userappdata}\GPTuner'));
      FileCopy(ExpandConstant('{localappdata}\Programs\GPTuner\settings.json'), SettingsFile, True);
    end;
    DelTree(ExpandConstant('{localappdata}\Programs\GPTuner'), True, True, True);
  end;

  // An old uninstaller that deleted the settings: put them back.
  if FileExists(BackupFile) then
  begin
    if not FileExists(SettingsFile) then
    begin
      ForceDirectories(ExpandConstant('{userappdata}\GPTuner'));
      FileCopy(BackupFile, SettingsFile, True);
      Log('Restored settings from ' + BackupFile);
    end;
    DeleteFile(BackupFile);
  end;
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

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and (not WebView2Installed) and (not WizardSilent) then
    MsgBox('GPTuner needs the Microsoft Edge WebView2 Runtime, which was not found.' + #13#10 +
           'Download the "Evergreen Bootstrapper" from Microsoft''s WebView2 page and run it.',
           mbInformation, MB_OK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    if MsgBox('Also delete your GPTuner settings (profiles, fan curve, overlay)?',
              mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      DelTree(ExpandConstant('{userappdata}\GPTuner'), True, True, True);
  end;
end;
