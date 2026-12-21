; The setup wizard for Orbit for Windows. Build it with installer/build.ps1.
;
; It installs for the current user only, with no admin rights, in %LOCALAPPDATA%\Programs\Orbit.
; Updating silently:  orbit-windows-setup.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /RELAUNCH
;   /RELAUNCH opens Orbit afterwards even if it wasn't open. Without it, Orbit reopens only if setup closed it.
; Removing silently:  unins000.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART
;   Add /REMOVESETTINGS to delete preferences too.

#ifndef AppVersion
  #error Use installer/build.ps1, which passes the version and the folder to install.
#endif
#define AppId "YQSoftwareSolutions.Orbit.Windows"
#define Repo "https://github.com/yifan117/yq-orbit-windows"

[Setup]
AppId={#AppId}
AppName=Orbit
AppVersion={#AppVersion}
AppVerName=Orbit {#AppVersion}
AppPublisher=YQ Software Solutions
AppPublisherURL=https://getorbitmac.com/
AppSupportURL={#Repo}
AppUpdatesURL={#Repo}/releases
AppCopyright=Copyright 2026 YQ Software Solutions
VersionInfoVersion={#NumericVersion}
VersionInfoTextVersion={#AppVersion}
VersionInfoProductTextVersion={#AppVersion}
VersionInfoDescription=Orbit for Windows Setup

PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\Orbit
AllowNetworkDrive=no
AllowUNCPath=no
MinVersion=10.0.19041
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

DisableWelcomePage=no
DisableDirPage=yes
DisableProgramGroupPage=yes
; The tasks are only offered the first time, so an update never undoes a later change.
UsePreviousTasks=no
; Orbit is asked to close in the code below. Windows' Restart Manager could force it.
CloseApplications=no
RestartApplications=no

OutputBaseFilename=orbit-windows-setup
Compression=lzma2/max
SolidCompression=yes
SetupIconFile=..\src\Orbit.Windows\Assets\Orbit.ico
UninstallDisplayIcon={app}\Orbit.exe
UninstallDisplayName=Orbit
WizardStyle=modern dynamic
WizardImageFile={#Images}\side.png
WizardSmallImageFile={#Images}\corner.png

; Signing: sign Orbit.exe before this runs, then the finished setup program. To sign the uninstaller as well,
; add SignTool here and pass its command to ISCC with /S. Keep certificates and keys out of this repository.

[Messages]
SetupAppTitle=Orbit Setup
SetupWindowTitle=Orbit Setup
WelcomeLabel1=Set up Orbit
WelcomeLabel2=This installs [name/ver] for your Windows account. It doesn't need administrator rights or change anything for other people who use this PC.%n%nIf Orbit is open, it closes while it's being installed. Your settings are kept.
WizardSelectTasks=Choose extras
SelectTasksDesc=These are optional.
SelectTasksLabel2=Orbit is always added to the Start menu. Tick anything else you want, then click Next.
FinishedHeadingLabel=Orbit is ready
FinishedLabelNoIcons=Orbit sits at the top of your screen. Press Ctrl+Alt+O to open it from anywhere.%n%nTo remove it later, go to Installed apps in Windows Settings.
FinishedLabel=Orbit sits at the top of your screen. Press Ctrl+Alt+O to open it from anywhere.%n%nTo remove it later, go to Installed apps in Windows Settings.
ConfirmUninstall=Remove %1 from your Windows account?

[Tasks]
Name: startup; Description: "{code:StartupLabel}"; Flags: unchecked; Check: FirstInstall
Name: desktopicon; Description: "Add a desktop shortcut"; Flags: unchecked; Check: FirstInstall

[Files]
; Orbit.exe goes last, so a failure before it leaves the old version working.
Source: "{#Source}\*"; Excludes: "Orbit.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Source}\Orbit.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\Orbit"; Filename: "{app}\Orbit.exe"
Name: "{userdesktop}\Orbit"; Filename: "{app}\Orbit.exe"; Tasks: desktopicon

[Registry]
; Orbit compares InstallDir with its own folder to tell an installed copy from one unzipped elsewhere.
Root: HKCU; Subkey: "Software\YQ Software Solutions"; Flags: uninsdeletekeyifempty
Root: HKCU; Subkey: "Software\YQ Software Solutions\Orbit"; ValueType: string; ValueName: "InstallDir"; ValueData: "{app}"; Flags: uninsdeletevalue uninsdeletekeyifempty
; The same entry as Open Orbit when I sign in to Windows in Orbit's settings.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Orbit"; ValueData: """{app}\Orbit.exe"" --background"; Tasks: startup

[Run]
Filename: "{app}\Orbit.exe"; Description: "Open Orbit"; Flags: nowait postinstall skipifsilent
Filename: "{app}\Orbit.exe"; Parameters: "--background"; Flags: nowait runasoriginaluser skipifnotsilent; Check: ShouldReopen

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#AppId}_is1';
  // Both names are in App.xaml.cs.
  OrbitMutex = '{#AppId}';
  OrbitQuitEvent = '{#AppId}.Quit';
  SetupMutex = '{#AppId}.Setup';
  EventModifyState = 2;
  WaitTimedOut = $102;
  ReparsePoint = $400;

var
  InstalledVersion: String;
  OrbitPath: String;
  ClosedOrbit, Installed, RemoveSettings: Boolean;
  SetupHandle: THandle;

function OpenEvent(Access: LongWord; Inherit: BOOL; Name: String): THandle; external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Event: THandle): BOOL; external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): BOOL; external 'CloseHandle@kernel32.dll stdcall';

function CreateNamedMutex(Attributes: LongWord; Owned: BOOL; Name: String): THandle; external 'CreateMutexW@kernel32.dll stdcall';
function WaitForObject(Handle: THandle; Milliseconds: LongWord): LongWord; external 'WaitForSingleObject@kernel32.dll stdcall';
function ReleaseNamedMutex(Handle: THandle): BOOL; external 'ReleaseMutex@kernel32.dll stdcall';
function GetAttributes(Name: String): LongWord; external 'GetFileAttributesW@kernel32.dll stdcall';

// One setup or uninstall at a time. Windows frees this if the program holding it ends.

function TakeTurn(Silent: Boolean): Boolean;
var
  Handle: THandle;
  Patience: LongWord;
begin
  Result := SetupHandle <> 0;
  if Result then exit;
  if Silent then Patience := 60000 else Patience := 3000;
  Handle := CreateNamedMutex(0, False, SetupMutex);
  if Handle = 0 then exit;
  Result := WaitForObject(Handle, Patience) < WaitTimedOut;
  while not Result do begin
    if SuppressibleMsgBox('Orbit is already being installed, updated or removed.' + #13#10#13#10 +
      'Wait for that to finish, then click Retry.', mbError, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then break;
    Result := WaitForObject(Handle, Patience) < WaitTimedOut;
  end;
  if Result then SetupHandle := Handle else CloseHandle(Handle);
end;

procedure EndTurn;
begin
  if SetupHandle = 0 then exit;
  ReleaseNamedMutex(SetupHandle);
  CloseHandle(SetupHandle);
  SetupHandle := 0;
end;

// Closing Orbit

function IsInUse(const Name: String): Boolean;
var
  Stream: TFileStream;
begin
  Result := False;
  if not FileExists(Name) then exit;
  try
    // Windows refuses to open a running program for writing.
    Stream := TFileStream.Create(Name, fmOpenReadWrite or fmShareDenyNone);
    Stream.Free;
  except
    Result := True;
  end;
end;

function AskOrbitToQuit: Boolean;
var
  Event: THandle;
begin
  Event := OpenEvent(EventModifyState, False, OrbitQuitEvent);
  Result := Event <> 0;
  if Result then begin
    SetEvent(Event);
    CloseHandle(Event);
  end;
end;

// AnyCopy also counts an Orbit running from another folder, because only one can be open at a time.
function IsOrbitOpen(AnyCopy: Boolean): Boolean;
begin
  Result := (AnyCopy and CheckForMutexes(OrbitMutex)) or IsInUse(OrbitPath);
end;

// Orbit quits as it does from its own menu, so it saves first. It's never forced to close.
// When Orbit starts an update as it quits, it can't be asked again, but its program file takes a moment to be free.
function CloseOrbit(AnyCopy: Boolean): Boolean;
var
  Waited: Integer;
  Asked: Boolean;
begin
  Asked := False;
  Waited := 0;
  Result := not IsOrbitOpen(AnyCopy);
  while not Result and ((Waited < 2000) or ((Asked or not CheckForMutexes(OrbitMutex)) and (Waited < 20000))) do begin
    if not Asked then Asked := AskOrbitToQuit;
    Sleep(100);
    Waited := Waited + 100;
    Result := not IsOrbitOpen(AnyCopy);
  end;
end;

// The first beta can't be asked to quit, so the person has to do it.
function CloseOrbitOrAsk(AnyCopy: Boolean): Boolean;
begin
  Result := CloseOrbit(AnyCopy);
  while not Result do begin
    if SuppressibleMsgBox('Orbit is still open.' + #13#10#13#10 +
      'Right-click its icon beside the clock, choose Quit Orbit, then click Retry.',
      mbError, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then exit;
    Result := CloseOrbit(AnyCopy);
  end;
end;

// Versions such as 0.1.0-beta.2, in Semantic Versioning order

// Never assign the result to the variable being read. Pascal Script would use one variable for both.
function TakePart(var Text: String; const Separator: String): String;
var
  At: Integer;
begin
  At := Pos(Separator, Text);
  if At = 0 then At := Length(Text) + 1;
  Result := Copy(Text, 1, At - 1);
  Delete(Text, 1, At);
end;

function CompareParts(const A, B: String): Integer;
var
  X, Y: Integer;
begin
  X := StrToIntDef(A, -1);
  Y := StrToIntDef(B, -1);
  if (X >= 0) and (Y >= 0) then Result := X - Y
  else if X >= 0 then Result := -1
  else if Y >= 0 then Result := 1
  else Result := CompareStr(A, B);
end;

function CompareVersions(A, B: String): Integer;
var
  CoreA, CoreB, PartA, PartB: String;
  I: Integer;
begin
  // Build details after a plus sign don't count.
  PartA := TakePart(A, '+');
  PartB := TakePart(B, '+');
  A := PartA;
  B := PartB;
  CoreA := TakePart(A, '-');
  CoreB := TakePart(B, '-');
  Result := 0;
  for I := 1 to 3 do begin
    PartA := TakePart(CoreA, '.');
    PartB := TakePart(CoreB, '.');
    if Result = 0 then Result := CompareParts(PartA, PartB);
  end;
  if (Result <> 0) or (A = B) then exit;
  // A finished version is newer than its betas.
  if A = '' then Result := 1
  else if B = '' then Result := -1;
  while (Result = 0) and ((A <> '') or (B <> '')) do
    if A = '' then Result := -1
    else if B = '' then Result := 1
    else begin
      PartA := TakePart(A, '.');
      PartB := TakePart(B, '.');
      Result := CompareParts(PartA, PartB);
    end;
end;

// Setup

function FirstInstall: Boolean;
begin
  Result := InstalledVersion = '';
end;

function StartupLabel(Param: String): String;
var
  Command: String;
begin
  Result := 'Open Orbit when I sign in to Windows';
  if RegQueryStringValue(HKCU, RunKey, 'Orbit', Command) and
    (Pos(Lowercase(ExpandConstant('{localappdata}\Programs\Orbit\')), Lowercase(Command)) = 0) then
    Result := Result + ' (replaces another copy of Orbit that opens now)';
end;

function ShouldReopen: Boolean;
var
  I: Integer;
begin
  Result := ClosedOrbit;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/RELAUNCH') = 0 then Result := True;
end;

function ReadInstalledVersion: String;
begin
  if not RegQueryStringValue(HKCU, UninstallKey, 'DisplayVersion', Result) then Result := '';
end;

function AllowsThisVersion: Boolean;
begin
  Result := True;
  if (InstalledVersion <> '') and (CompareVersions(InstalledVersion, '{#AppVersion}') > 0) then
    Result := SuppressibleMsgBox('Orbit ' + InstalledVersion + ' is already installed, and it''s newer than this one.' + #13#10#13#10 +
      'Replace it with the older Orbit {#AppVersion}?', mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES;
end;

function InitializeSetup: Boolean;
begin
  if RegQueryStringValue(HKCU, 'Software\YQ Software Solutions\Orbit', 'InstallDir', OrbitPath) then OrbitPath := OrbitPath + '\Orbit.exe';
  InstalledVersion := ReadInstalledVersion;
  Result := AllowsThisVersion;
end;

// Another setup or uninstall may have finished since this one started.
function RecheckVersion: String;
var
  Before: String;
begin
  Result := '';
  Before := InstalledVersion;
  InstalledVersion := ReadInstalledVersion;
  if InstalledVersion = Before then exit;
  if WizardSilent and (InstalledVersion = '') then Result := 'Orbit was removed, so it was not updated.'
  else if not AllowsThisVersion then Result := 'A newer Orbit is installed, so nothing was changed.';
end;

// While an uninstaller is open, even at its first question, it keeps its files in use. Setup would then add
// a second uninstaller that only knows about part of Orbit. The wait is for one that's just finishing.
function UninstallerIsOpen: Boolean;
var
  Waited: Integer;
begin
  Waited := 0;
  repeat
    Result := IsInUse(ExpandConstant('{app}\unins000.exe')) or IsInUse(ExpandConstant('{app}\unins000.dat'));
    if Result then Sleep(100);
    Waited := Waited + 100;
  until not Result or (Waited > 3000);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  WasOpen: Boolean;
begin
  if not TakeTurn(WizardSilent) then begin
    Result := 'Orbit is already being installed, updated or removed, so nothing was changed.';
    exit;
  end;
  Result := RecheckVersion;
  if Result <> '' then exit;
  OrbitPath := ExpandConstant('{app}\Orbit.exe');
  if UninstallerIsOpen then begin
    Result := 'Orbit''s uninstaller is open, so nothing was installed. Close it and run setup again.';
    exit;
  end;
  // Not IsOrbitOpen. An Orbit the person has just quit can still be closing, and shouldn't come back.
  WasOpen := CheckForMutexes(OrbitMutex);
  if CloseOrbitOrAsk(True) then ClosedOrbit := ClosedOrbit or WasOpen
  else Result := 'Orbit is still open, so nothing was installed. Quit Orbit and run setup again.';
  // Closing Orbit can take a while, so someone may have started uninstalling.
  if (Result = '') and UninstallerIsOpen then
    Result := 'Orbit''s uninstaller is open, so nothing was installed. Close it and run setup again.';
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep <> ssPostInstall then exit;
  Installed := True;
  // Don't hold up an uninstall while the last page is open.
  if not WizardSilent then EndTurn;
end;

// If installing failed after Orbit was closed for it, open the copy that's still there.
procedure DeinitializeSetup;
var
  Code: Integer;
begin
  // Without a turn, another setup may be replacing that copy right now.
  if not Installed and ShouldReopen and (SetupHandle <> 0) and FileExists(OrbitPath) and not CheckForMutexes(OrbitMutex) then
    ExecAsOriginalUser(OrbitPath, '--background', '', SW_SHOWNORMAL, ewNoWait, Code);
end;

// Uninstall

function SettingsFolder: String;
begin
  Result := ExpandConstant('{userappdata}\YQ Software Solutions\Orbit');
end;

procedure ChooseSettings;
var
  I: Integer;
begin
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/REMOVESETTINGS') = 0 then RemoveSettings := True;
  if RemoveSettings or not DirExists(SettingsFolder) then exit;
  RemoveSettings := SuppressibleMsgBox('Remove your Orbit settings too?' + #13#10#13#10 +
    'This deletes your preferences, quick note, snippets, shelf list and focus history. The files on your shelf aren''t touched.' + #13#10#13#10 +
    'Choose No if you use another copy of Orbit or might install it again.',
    mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES;
end;

// Someone can move a folder elsewhere and leave a link. Windows would remove the link even if the real folder isn't empty.
function IsLink(const Name: String): Boolean;
var
  Attributes: LongWord;
begin
  Attributes := GetAttributes(Name);
  Result := (Attributes <> $FFFFFFFF) and (Attributes and ReparsePoint <> 0);
end;

procedure RemoveEmptyFolder(const Name: String);
begin
  if not IsLink(Name) then RemoveDir(Name);
end;

// Only files Orbit writes. Each folder goes only if nothing else is in it.
procedure DeleteSettings;
begin
  DeleteFile(SettingsFolder + '\settings.json');
  DeleteFile(SettingsFolder + '\settings.json.tmp');
  DeleteFile(SettingsFolder + '\settings.damaged.json');
  DeleteFile(SettingsFolder + '\settings.damaged-2.json');
  DeleteFile(SettingsFolder + '\settings.damaged-3.json');
  DeleteFile(SettingsFolder + '\settings.damaged-4.json');
  DeleteFile(SettingsFolder + '\settings.damaged-5.json');
  DeleteFile(SettingsFolder + '\note.txt');
  DeleteFile(SettingsFolder + '\note.txt.tmp');
  DeleteFile(SettingsFolder + '\note.txt.new');
  DeleteFile(SettingsFolder + '\note.kept.txt');
  DeleteFile(SettingsFolder + '\note.kept-2.txt');
  DeleteFile(SettingsFolder + '\note.kept-3.txt');
  DeleteFile(SettingsFolder + '\note.kept-4.txt');
  DeleteFile(SettingsFolder + '\note.kept-5.txt');
  DeleteFile(SettingsFolder + '\updates.json');
  DeleteFile(SettingsFolder + '\updates.json.tmp');
  DeleteFile(SettingsFolder + '\errors.log');
  RemoveEmptyFolder(SettingsFolder);
  RemoveEmptyFolder(ExtractFileDir(SettingsFolder));
end;

function IsDownloadFolder(const Find: TFindRec): Boolean;
var
  I: Integer;
begin
  Result := (Find.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0) and (Find.Attributes and ReparsePoint = 0) and (Length(Find.Name) = 32);
  for I := 1 to Length(Find.Name) do
    if Pos(Lowercase(Copy(Find.Name, I, 1)), '0123456789abcdef') = 0 then Result := False;
end;

// Updates Orbit downloaded, each in a folder named with 32 random hexadecimal digits.
procedure DeleteDownloads;
var
  Orbit, Updates: String;
  Find: TFindRec;
begin
  Orbit := ExpandConstant('{localappdata}\YQ Software Solutions\Orbit');
  Updates := Orbit + '\Updates';
  // Orbit doesn't download through a link, so nothing beyond one is its own.
  if IsLink(Updates) or IsLink(Orbit) or IsLink(ExtractFileDir(Orbit)) then exit;
  if FindFirst(Updates + '\*', Find) then
    try
      repeat
        if IsDownloadFolder(Find) then begin
          DeleteFile(Updates + '\' + Find.Name + '\orbit-windows-setup.exe');
          RemoveDir(Updates + '\' + Find.Name);
        end;
      until not FindNext(Find);
    finally
      FindClose(Find);
    end;
  RemoveEmptyFolder(Updates);
  RemoveEmptyFolder(Orbit);
  RemoveEmptyFolder(ExtractFileDir(Orbit));
end;

// Another copy of Orbit can own the startup entry, so remove it only if it opens this one.
procedure RemoveStartup;
var
  Command: String;
begin
  if RegQueryStringValue(HKCU, RunKey, 'Orbit', Command) and (CompareText(Command, '"' + OrbitPath + '" --background') = 0) then
    RegDeleteValue(HKCU, RunKey, 'Orbit');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then begin
    OrbitPath := ExpandConstant('{app}\Orbit.exe');
    if not TakeTurn(UninstallSilent) or not CloseOrbitOrAsk(False) then Abort;
    // After closing, because Orbit first saves a new user's settings when it quits.
    ChooseSettings;
    RemoveStartup;
  end
  else if CurUninstallStep = usPostUninstall then begin
    DeleteDownloads;
    if RemoveSettings then DeleteSettings;
  end;
end;
