#ifndef AppVersion
  #define AppVersion "0.4.0"
#endif
#ifndef StageDir
  #define StageDir "..\artifacts\installer-stage"
#endif
#ifndef OutDir
  #define OutDir "..\artifacts"
#endif

[Setup]
AppId={{8F6C2B54-2E9E-4B11-94A7-7D4C30A18B01}
AppName=ThinkFan
AppVersion={#AppVersion}
AppVerName=ThinkFan {#AppVersion} (ThinkPad E14 Gen 6)
AppPublisher=ThinkFan
DefaultDirName={autopf}\ThinkFan
DefaultGroupName=ThinkFan
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern dynamic
CloseApplications=yes
RestartApplications=no
UninstallDisplayIcon={app}\ThinkFan.App.exe
OutputDir={#OutDir}
OutputBaseFilename=ThinkFan-E14Gen6-{#AppVersion}-Setup

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional options:"; Flags: unchecked
Name: "readonly"; Description: "Read-only monitoring mode (disable all EC fan writes)"; GroupDescription: "Control mode:"; Flags: unchecked

[Files]
Source: "{#StageDir}\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#StageDir}\redist\PawnIO_setup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall

[Icons]
Name: "{group}\ThinkFan"; Filename: "{app}\ThinkFan.App.exe"
Name: "{autodesktop}\ThinkFan"; Filename: "{app}\ThinkFan.App.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\ThinkFan.App.exe"; Description: "Launch ThinkFan"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallDelete]
Type: files; Name: "{app}\client.sid"
Type: files; Name: "{app}\control.mode"
Type: files; Name: "{app}\PawnIOLib.dll"
Type: filesandordirs; Name: "{app}"

[Code]
var
  RebootNeeded: Boolean;

function VariantToTrimmedString(const V: Variant): string;
var
  S: string;
begin
  if VarIsNull(V) or VarIsEmpty(V) then
    Result := ''
  else
  begin
    S := V;
    Result := Trim(S);
  end;
end;

function IsSupportedMachine(var FoundModel, FoundBios: string): Boolean;
var
  Locator, Services, Items, Item: Variant;
  I: Integer;
begin
  Result := False;
  FoundModel := '';
  FoundBios := '';
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Services := Locator.ConnectServer('', 'root\CIMV2');

    Items := Services.ExecQuery('SELECT Model FROM Win32_ComputerSystem');
    for I := 0 to Items.Count - 1 do
    begin
      Item := Items.ItemIndex(I);
      FoundModel := VariantToTrimmedString(Item.Model);
    end;

    Items := Services.ExecQuery('SELECT SMBIOSBIOSVersion FROM Win32_BIOS');
    for I := 0 to Items.Count - 1 do
    begin
      Item := Items.ItemIndex(I);
      FoundBios := VariantToTrimmedString(Item.SMBIOSBIOSVersion);
    end;

    Result := (UpperCase(FoundModel) = '21M7CTO1WW') and
              ((UpperCase(FoundBios) = 'R2JET48W(1.25 )') or (UpperCase(FoundBios) = 'R2JET48W(1.25)'));
  except
    Result := False;
  end;
end;

function FindConflictingFanTool(): string;
var
  Locator, Services, Items, Item: Variant;
  I: Integer;
  ProcName, UpperName: string;
begin
  Result := '';
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Services := Locator.ConnectServer('', 'root\CIMV2');
    Items := Services.ExecQuery('SELECT Name FROM Win32_Process');
    for I := 0 to Items.Count - 1 do
    begin
      Item := Items.ItemIndex(I);
      ProcName := VariantToTrimmedString(Item.Name);
      if ProcName <> '' then
      begin
        UpperName := UpperCase(ProcName);
        if (Pos('TPFANCTRL', UpperName) = 1) or
           (Pos('TPFANCONTROL', UpperName) = 1) or
           (Pos('THINKPADFANCONTROL', UpperName) = 1) or
           (UpperName = 'FANCONTROL.EXE') then
        begin
          Result := ProcName;
          Exit;
        end;
      end;
    end;
  except
  end;
end;

procedure StopAndDeleteServiceIfPresent();
var
  Rc, Waited: Integer;
  ScPath: string;
begin
  ScPath := ExpandConstant('{sys}\sc.exe');
  if not Exec(ScPath, 'query ThinkFan', '', SW_HIDE, ewWaitUntilTerminated, Rc) or (Rc <> 0) then
    Exit;

  Exec(ScPath, 'stop ThinkFan', '', SW_HIDE, ewWaitUntilTerminated, Rc);
  Waited := 0;
  while Waited < 20000 do
  begin
    Sleep(500);
    Waited := Waited + 500;
    if not Exec(ScPath, 'query ThinkFan', '', SW_HIDE, ewWaitUntilTerminated, Rc) or (Rc <> 0) then
      Break;
    { Once the service executable can be opened exclusively or is deleted, we are stopped }
    if Exec(ExpandConstant('{cmd}'), '/C sc query ThinkFan | findstr /I "STOPPED" >nul', '', SW_HIDE, ewWaitUntilTerminated, Rc) and (Rc = 0) then
      Break;
  end;

  Exec(ScPath, 'delete ThinkFan', '', SW_HIDE, ewWaitUntilTerminated, Rc);
  Sleep(500);
end;

function InitializeSetup(): Boolean;
var
  Model, Bios, Conflict: string;
begin
  RebootNeeded := False;

  if not IsSupportedMachine(Model, Bios) then
  begin
    MsgBox(
      'This ThinkFan release is restricted to ThinkPad E14 Gen 6 (21M7CTO1WW) with BIOS R2JET48W(1.25 ).' + #13#10 + #13#10 +
      'Detected model: ' + Model + #13#10 +
      'Detected BIOS: ' + Bios + #13#10 + #13#10 +
      'Nothing was installed.',
      mbCriticalError, MB_OK);
    Result := False;
    Exit;
  end;

  Conflict := FindConflictingFanTool();
  if Conflict <> '' then
  begin
    MsgBox(
      'Close ' + Conflict + ' completely (including any tray icon or background service) before installing ThinkFan.',
      mbCriticalError, MB_OK);
    Result := False;
    Exit;
  end;

  Result := True;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Rc, Waited: Integer;
  ScPath, PawnIoDll, PawnIoSetup, ModeArg, SvcExe, AppExe: string;
begin
  ScPath := ExpandConstant('{sys}\sc.exe');

  if CurStep = ssInstall then
  begin
    StopAndDeleteServiceIfPresent();
    Exit;
  end;

  if CurStep <> ssPostInstall then
    Exit;

  { 1. Ensure PawnIO driver + PawnIOLib.dll are installed }
  PawnIoDll := ExpandConstant('{commonpf}\PawnIO\PawnIOLib.dll');
  if (not FileExists(PawnIoDll)) or
     (not Exec(ScPath, 'query PawnIO', '', SW_HIDE, ewWaitUntilTerminated, Rc)) or (Rc <> 0) then
  begin
    PawnIoSetup := ExpandConstant('{tmp}\PawnIO_setup.exe');
    if not Exec(PawnIoSetup, '-install -silent', '', SW_HIDE, ewWaitUntilTerminated, Rc) then
      RaiseException('Failed to launch bundled PawnIO_setup.exe.');
    if (Rc <> 0) and (Rc <> 3010) then
      RaiseException('PawnIO_setup.exe exited with code ' + IntToStr(Rc) + '.');
    if Rc = 3010 then
      RebootNeeded := True;
    if not FileExists(PawnIoDll) then
      RaiseException('PawnIO installation finished, but PawnIOLib.dll was not found under Program Files\PawnIO.');
  end;

  { 2. Stage PawnIOLib.dll, verify LpcACPIEC.bin SHA-256, write client.sid & control.mode, apply protected ACL }
  if WizardIsTaskSelected('readonly') then
    ModeArg := 'readonly'
  else
    ModeArg := 'live';

  SvcExe := ExpandConstant('{app}\ThinkFan.Service.exe');
  if not Exec(SvcExe, '--configure-install ' + ModeArg, '', SW_HIDE, ewWaitUntilTerminated, Rc) or (Rc <> 0) then
    RaiseException('ThinkFan installation configuration failed (exit code ' + IntToStr(Rc) + ').');

  { 3. Register and start the ThinkFan Windows Service }
  if not Exec(ScPath,
    'create ThinkFan binPath= "\"' + SvcExe + '\"" start= auto DisplayName= "ThinkFan (ThinkPad E14 Gen 6)"',
    '', SW_HIDE, ewWaitUntilTerminated, Rc) or (Rc <> 0) then
    RaiseException('Failed to register ThinkFan Windows Service (sc create exit ' + IntToStr(Rc) + ').');

  if not Exec(ScPath, 'start ThinkFan', '', SW_HIDE, ewWaitUntilTerminated, Rc) or (Rc <> 0) then
    RaiseException('Failed to start ThinkFan Windows Service (sc start exit ' + IntToStr(Rc) + '). Check Event Viewer > Windows Logs > Application.');

  Waited := 0;
  while Waited < 15000 do
  begin
    if Exec(ExpandConstant('{cmd}'), '/C sc query ThinkFan | findstr /I "RUNNING" >nul', '', SW_HIDE, ewWaitUntilTerminated, Rc) and (Rc = 0) then
      Break;
    Sleep(400);
    Waited := Waited + 400;
  end;

  { 4. Verify live IPC telemetry and BIOS ownership (0x80) as the interactive user }
  AppExe := ExpandConstant('{app}\ThinkFan.App.exe');
  if not ExecAsOriginalUser(AppExe, '--check', '', SW_HIDE, ewWaitUntilTerminated, Rc) then
    Rc := -1;

  if Rc <> 0 then
  begin
    Exec(ScPath, 'stop ThinkFan', '', SW_HIDE, ewWaitUntilTerminated, Waited);
    RaiseException(
      'ThinkFan service startup check failed (ThinkFan.App.exe --check exited with ' + IntToStr(Rc) + ').' + #13#10 +
      'Check Event Viewer > Windows Logs > Application for details.');
  end;
end;

function NeedRestart(): Boolean;
begin
  Result := RebootNeeded;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    StopAndDeleteServiceIfPresent();
  end;
end;
