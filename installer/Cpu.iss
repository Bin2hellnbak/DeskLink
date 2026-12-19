[Setup]
AppId={{83485025-3DA1-46EE-BB55-7403F2FE5928}
AppName=DeskLink CPU
AppVersion={#AppVersion}
AppPublisher=Bin2hellnbak
DefaultDirName={commonpf64}\DeskLink CPU
UsePreviousAppDir=no
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
OutputBaseFilename=DeskLink-CPU-Setup
SetupIconFile=..\DeskLink.ico
SetupMutex=DeskLink.Cpu.Setup
CloseApplications=no
RestartApplications=no
WizardStyle=modern
Compression=lzma2/fast

[Files]
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: ignoreversion

[UninstallDelete]
Type: files; Name: "{app}\owner.sid"

[Code]
function SC(Args: String): Boolean;
var
  Code: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\sc.exe'), Args, '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
end;

var
  Upgrading: Boolean;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Image: String;
begin
  Result := '';
  if not SC('query PawnIO') then
    Result := 'Install PawnIO from https://pawnio.eu/ before installing DeskLink CPU.'
  else if CompareText(ExpandConstant('{app}'), ExpandConstant('{commonpf64}\DeskLink CPU')) <> 0 then
    Result := 'DeskLink CPU must be installed in Program Files.'
  else if SC('query DeskLinkCpu') then begin
    if not RegQueryStringValue(HKLM64, 'SYSTEM\CurrentControlSet\Services\DeskLinkCpu', 'ImagePath', Image)
       or (CompareText(Image, '"' + ExpandConstant('{app}\DeskLinkCpu.exe') + '"') <> 0)
       or not FileExists(ExpandConstant('{app}\owner.sid')) then begin
      Result := 'Unexpected DeskLink CPU installation. Check the service path.';
      Exit;
    end;
    Upgrading := True;
    SC('stop DeskLinkCpu');
    Sleep(3500);
  end;
end;

procedure CurStepChanged(Step: TSetupStep);
var
  Code: Integer;
  Host: String;
begin
  if Step <> ssPostInstall then Exit;
  if Upgrading then begin
    if not SC('config DeskLinkCpu depend= PawnIO') then RaiseException('Could not configure PawnIO.');
    if not SC('start DeskLinkCpu') then RaiseException('Could not restart DeskLink CPU.');
    Exit;
  end;
  Host := ExpandConstant('{app}\DeskLinkCpu.exe');
  if not Exec(Host, '--owner', '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
    RaiseException('Cannot restrict the temperature reading to this account.');
  if not SC('create DeskLinkCpu binPath= "\"' + Host + '\"" start= auto depend= PawnIO DisplayName= "DeskLink CPU"') then
    RaiseException('Could not register DeskLink CPU.');
  if not SC('privs DeskLinkCpu SeChangeNotifyPrivilege/SeCreateGlobalPrivilege') then begin
    SC('delete DeskLinkCpu');
    RaiseException('Could not limit service privileges.');
  end;
  if not SC('start DeskLinkCpu') then begin
    SC('delete DeskLinkCpu');
    RaiseException('Could not start DeskLink CPU.');
  end;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
begin
  if Step = usUninstall then begin
    SC('stop DeskLinkCpu');
    Sleep(1200);
    SC('delete DeskLinkCpu');
  end;
end;
