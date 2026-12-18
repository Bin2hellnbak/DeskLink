[Setup]
AppId={{A16B7678-A58F-4C06-9AA7-6227A1E4D551}
AppName=DeskLink Aura
AppVersion={#AppVersion}
AppPublisher=Bin2hellnbak
DefaultDirName={commonpf64}\DeskLink Aura
UsePreviousAppDir=no
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
OutputBaseFilename=DeskLink-Aura-Setup
SetupIconFile=..\DeskLink.ico
SetupMutex=DeskLink.Aura.Setup
CloseApplications=no
RestartApplications=no
WizardStyle=modern
Compression=lzma2/fast

[Files]
Source: "{#Payload}\DeskLinkAura.exe"; DestDir: "{app}"; Flags: ignoreversion

[UninstallDelete]
Type: files; Name: "{app}\owner.sid"

[Code]
function SC(Args: String): Boolean;
var
  Code: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\sc.exe'), Args, '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if CompareText(ExpandConstant('{app}'), ExpandConstant('{commonpf64}\DeskLink Aura')) <> 0 then
    Result := 'DeskLink Aura must be installed in Program Files.'
  else if SC('query DeskLinkAura') then
    Result := 'Remove the existing DeskLink Aura service in Installed apps before reinstalling.';
end;

procedure CurStepChanged(Step: TSetupStep);
var
  Code: Integer;
  Host: String;
begin
  if Step <> ssPostInstall then Exit;
  Host := ExpandConstant('{app}\DeskLinkAura.exe');
  if not Exec(Host, '--owner', '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
    RaiseException('Cannot restrict the lighting pipe to this account.');
  if not SC('create DeskLinkAura binPath= "\"' + Host + '\"" start= auto DisplayName= "DeskLink Aura"') then
    RaiseException('Could not register DeskLink Aura.');
  if not SC('start DeskLinkAura') then begin
    SC('delete DeskLinkAura');
    RaiseException('Could not start DeskLink Aura.');
  end;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
begin
  if Step = usUninstall then begin
    SC('stop DeskLinkAura');
    Sleep(1200);
    SC('delete DeskLinkAura');
  end;
end;
