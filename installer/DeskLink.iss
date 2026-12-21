#ifndef AppVersion
  #error Supply AppVersion via build.ps1
#endif
#ifndef Payload
  #error Supply Payload via build.ps1
#endif

[Setup]
AppId={{5DBD4299-D34D-43C3-AC54-CBD498C973AF}
AppName=DeskLink
AppVersion={#AppVersion}
AppPublisher=Bin2hellnbak
AppPublisherURL=https://github.com/Bin2hellnbak/DeskLink
AppSupportURL=https://github.com/Bin2hellnbak/DeskLink/issues
DefaultDirName={localappdata}\Programs\DeskLink
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
UninstallDisplayIcon={app}\DeskLink.exe
SetupIconFile=..\DeskLink.ico
WizardStyle=modern
OutputBaseFilename=DeskLink-Setup-x64
Compression=lzma2/fast
SolidCompression=yes
CloseApplications=no
RestartApplications=no
SetupMutex=DeskLink.Setup.5DBD4299
VersionInfoVersion={#AppVersion}.0
VersionInfoDescription=DeskLink for Windows

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "{#Payload}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{userprograms}\DeskLink"; Filename: "{app}\DeskLink.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\DeskLink"; Filename: "{app}\DeskLink.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\DeskLink.exe"; Description: "Open DeskLink"; Flags: nowait postinstall skipifsilent

[Code]
function RegisterWindowMessage(Name: String): Cardinal;
  external 'RegisterWindowMessageW@user32.dll stdcall';

function StopDeskLink(): Boolean;
var
  I: Integer;
begin
  Result := True;
  if not CheckForMutexes('Local\DeskLink.Lighting') then Exit;
  PostMessage($FFFF, RegisterWindowMessage('DeskLink.Quit.5DBD4299'), 0, 0);
  for I := 1 to 60 do begin
    Sleep(100);
    if not CheckForMutexes('Local\DeskLink.Lighting') then Exit;
  end;
  Result := False;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not StopDeskLink() then
    Result := 'Please right-click the DeskLink tray icon, select Exit and retry.';
end;

procedure UpdateStartup(Arg: String);
var
  Code: Integer;
begin
  if not Exec(ExpandConstant('{app}\DeskLink.exe'), Arg, ExpandConstant('{app}'),
              SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then begin
    Log('Could not update DeskLink startup. Exit code ' + IntToStr(Code));
    SuppressibleMsgBox('Windows could not update DeskLink startup. Check Start at sign-in in DeskLink or Windows Task Scheduler.', mbError, MB_OK, IDOK);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then begin
    UpdateStartup('--setup-startup');
    if FileExists(ExpandConstant('{app}\iCUESDK.x64_2019.dll')) and
      (CompareText(GetSHA256OfFile(ExpandConstant('{app}\iCUESDK.x64_2019.dll')),
        'D72FD819B91FD1D3B0C3DB2EA17A47DCFE3B38E26269AA967ECFEE10D2E93884') = 0) then
        DeleteFile(ExpandConstant('{app}\iCUESDK.x64_2019.dll'));
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then begin
    if not StopDeskLink() then begin
      MsgBox('Exit DeskLink from the tray and run uninstall again.', mbError, MB_OK);
      Abort;
    end;
    if FileExists(ExpandConstant('{app}\DeskLink.exe')) then
      UpdateStartup('--cleanup-startup');
  end;
end;
