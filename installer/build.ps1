param([string]$Compiler = 'ISCC.exe', [string]$Output = 'bin\Setup')
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    & (Join-Path $PSScriptRoot 'icue.ps1')
    $version = ([xml](Get-Content DeskLink.csproj -Raw)).Project.PropertyGroup.Version
    $payload = Join-Path $PWD ("bin\publish-" + [guid]::NewGuid().ToString('N'))
    $out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
    New-Item -ItemType Directory -Path $out -Force | Out-Null
    dotnet publish DeskLink.csproj -c Release -r win-x64 --self-contained true -p:WindowsAppSDKSelfContained=true -o $payload
    if ($LASTEXITCODE) { throw 'Windows publish failed' }
    foreach ($file in @('DeskLink.exe','DeskLink.pri','App.xbf','DeskLink.ico','coreclr.dll','Microsoft.UI.Xaml.dll','Microsoft.UI.pri')) {
        if (!(Test-Path -LiteralPath (Join-Path $payload $file))) { throw "Missing $file" }
    }
    $cpu=Join-Path $PWD 'bin\DeskLinkCpu'
    dotnet publish installer/Cpu/DeskLinkCpu.csproj -c Release -o $cpu
    if ($LASTEXITCODE) { throw 'CPU service build failed' }
    & $Compiler /Qp "/O$payload" "/DAppVersion=$version" "/DPayload=$cpu" "$PSScriptRoot\Cpu.iss"
    if ($LASTEXITCODE) { throw 'CPU setup failed' }
    & $Compiler /Qp "/O$out" "/DAppVersion=$version" "/DPayload=$payload" "$PSScriptRoot\DeskLink.iss"
    if ($LASTEXITCODE) { throw 'Inno Setup failed' }
    Get-FileHash (Join-Path $out 'DeskLink-Setup-x64.exe')
    # Compile the isolated Aura service against Windows' built-in .NET Framework.
    $aura=Join-Path $PWD 'bin\Aura'
    New-Item -ItemType Directory -Path $aura -Force | Out-Null
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x86 /optimize+ /target:winexe "/out:$aura\DeskLinkAura.exe" /reference:System.ServiceProcess.dll /reference:Microsoft.CSharp.dll installer\AuraHost.cs Rainbow.cs
    if ($LASTEXITCODE) { throw 'Aura service build failed' }
    & $Compiler /Qp "/O$out" "/DAppVersion=$version" "/DPayload=$aura" "$PSScriptRoot\Aura.iss"
    if ($LASTEXITCODE) { throw 'Aura setup failed' }
    $direct=Join-Path $out 'DeskLink-Aura-Setup.exe'
    "$((Get-FileHash $direct).Hash)  DeskLink-Aura-Setup.exe" | Set-Content "$direct.sha256" -Encoding ascii
} finally {
    Pop-Location
}
