# Exercise the actual Inno extraction and reuse checks without touching the installed app.
param([string]$Compiler,[string]$Payload,[string]$Assets,[Parameter(Mandatory)][string]$Scratch)
$ErrorActionPreference="Stop"
$Payload=(Resolve-Path $Payload).Path
$Assets=(Resolve-Path $Assets).Path
$test=New-Item -Type Directory (Join-Path $Scratch 'packtest')
$source=Get-Content installer/DeskLink.iss -Raw
$source=$source.Replace('AppId={{5DBD4299-D34D-43C3-AC54-CBD498C973AF}',"AppId=Test$($test.Name)"+[Environment]::NewLine+"Uninstallable=no")
$source=$source.Replace('..\DeskLink.ico',"$PWD\DeskLink.ico").Replace('{localappdata}\Programs\DeskLink',"$test\app")
$source=$source.Substring(0,$source.IndexOf('[Icons]'))+$source.Substring($source.IndexOf('[Code]'))
$source=$source.Substring(0,$source.IndexOf('  if not StopDeskLink()'))+"end;"
$source=$source -replace "(?s)DownloadTemporaryFile\(.*?Digest, @ComponentProgress\);",@'
      if not FileCopy(ExpandConstant('{src}\') + 'DeskLink-' + Name + '.zip',ExpandConstant('{tmp}\') + Name + '.zip',False) then RaiseException('Missing test component');
'@
if($source.Contains('DownloadTemporaryFile(') -or $source.Contains('StopDeskLink() then') -or $source.Contains('[Run]') -or !$source.Contains("Uninstallable=no") -or !$source.Contains("$test\app")){throw "Unsafe fixture"}
$source|Set-Content "$test\test.iss"
& $Compiler /Qp "/O$test" "/DPacks=$Payload-packs" "/DAppVersion=2.25.0" "/DPayload=$Payload" "$test\test.iss"
if($LASTEXITCODE){throw 'Fixture compile failed'}
function Invoke-PackInstall($Name){
    $p=Start-Process "$test\DeskLink-Setup-x64.exe" -ArgumentList "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=`"$test\$Name.log`"" -WindowStyle Hidden -Wait -PassThru
    if($p.ExitCode){throw "Test exit $($p.ExitCode), see $test\$Name.log"}
}
foreach($key in 'runtime','winui','cpu'){Copy-Item "$Assets\DeskLink-$key.zip" "$test\DeskLink-$key.zip"}
Invoke-PackInstall 'fresh'
foreach($key in 'runtime','winui','cpu'){
    foreach($line in Get-Content "$Payload-packs\$key.txt"){
        if((Get-FileHash -LiteralPath "$test\app\$($line.Substring(65))").Hash -ne $line.Substring(0,64)){throw 'Bad component'}
    }
    Rename-Item -LiteralPath "$test\DeskLink-$key.zip" -NewName "$key.saved"
}
Invoke-PackInstall 'reuse'
Set-Content "$test\app\DeskLink-CPU-Setup.exe" 'corrupt'
Copy-Item "$test\cpu.saved" "$test\DeskLink-cpu.zip"
Invoke-PackInstall 'repair'
if((Get-FileHash "$test\app\DeskLink-CPU-Setup.exe").Hash -ne (Get-Content "$Payload-packs\cpu.txt" -First 1).Substring(0,64)){throw 'Repair failed'}
Write-Host 'Fresh install, no-download reuse and repair passed'
