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
#ifdef Packs
ArchiveExtraction=full
#endif
CloseApplications=no
RestartApplications=no
SetupMutex=DeskLink.Setup.5DBD4299
VersionInfoVersion={#AppVersion}.0
VersionInfoDescription=DeskLink for Windows

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
#ifdef Packs
#include AddBackslash(Packs) + "files.iss"
Source: "{#Payload}\DeskLink.*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion
Source: "{#Payload}\App.xbf"; DestDir: "{app}"; Flags: ignoreversion
#else
Source: "{#Payload}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs
#endif

[Icons]
Name: "{userprograms}\DeskLink"; Filename: "{app}\DeskLink.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\DeskLink"; Filename: "{app}\DeskLink.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\DeskLink.exe"; Description: "Open DeskLink"; Flags: nowait postinstall skipifsilent

Filename: "{app}\DeskLink.exe"; Parameters: "--startup"; Flags: nowait; Check: IsUpdate

[Code]
function IsUpdate: Boolean;
begin
  Result := ExpandConstant('{param:DESKLINKUPDATE|0}') = '1';
end;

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

#ifdef Packs
var
  ComponentPage: TOutputProgressWizardPage;

procedure InitializeWizard;
begin
  ComponentPage := CreateOutputProgressPage('Preparing DeskLink',
    'Setup downloads only missing or changed components.');
end;

function ComponentProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  if ProgressMax > 0 then
    ComponentPage.SetProgress(Progress, ProgressMax);
  Result := True;
end;

procedure EnsurePack(Name, Version, Digest: String);
var
  Lines: TArrayOfString;
  I: Integer;
  Target: String;
begin
  ExtractTemporaryFile(Name + '.txt');
  if not LoadStringsFromFile(ExpandConstant('{tmp}\') + Name + '.txt', Lines) then
    RaiseException('Cannot read component inventory');
  for I := 0 to GetArrayLength(Lines)-1 do begin
    Target := ExpandConstant('{app}\') + Copy(Lines[I], 66, MaxInt);
    if (not FileExists(Target)) or (CompareText(GetSHA256OfFile(Target), Copy(Lines[I],1,64)) <> 0) then begin
      if Name = 'runtime' then ComponentPage.SetText('Downloading .NET', '')
      else if Name = 'winui' then ComponentPage.SetText('Downloading Windows app components', '')
      else ComponentPage.SetText('Downloading the CPU sensor setup files', '');
      ComponentPage.SetProgress(0, 100);
      DownloadTemporaryFile('https://github.com/Bin2hellnbak/DeskLink/releases/download/v' +
        Version + '/DeskLink-' + Name + '.zip', Name + '.zip', Digest, @ComponentProgress);
      Exit;
    end;
  end;
end;
#endif

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
#ifdef Packs
  ComponentPage.Show;
  try
    try
      ComponentPage.SetText('Checking installed components', '');
#include AddBackslash(Packs) + "prepare.iss"
    except
      Result := 'DeskLink could not prepare its components. Check your internet connection and try again.' + #13#10#13#10 + GetExceptionMessage;
      Exit;
    end;
  finally
    ComponentPage.Hide;
  end;
#endif
  if IsUpdate and (not CheckForMutexes('Local\DeskLink.Lighting')) then begin
    Result := 'DeskLink has already closed. Reopen it and check for updates again.';
    Exit;
  end;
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
