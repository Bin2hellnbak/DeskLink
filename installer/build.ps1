param([string]$Compiler = 'ISCC.exe', [string]$Output = 'bin\Setup', [switch]$Online, [string]$Previous)
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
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
    # Keep unrelated main-app commits out of the helper binary and its PDB identity.
    dotnet publish installer/Cpu/DeskLinkCpu.csproj -c Release -o $cpu -p:IncludeSourceRevisionInInformationalVersion=false -p:DebugType=None -p:DebugSymbols=false
    if ($LASTEXITCODE) { throw 'CPU service build failed' }
    & $Compiler /Qp "/O$payload" "/DAppVersion=$version" "/DPayload=$cpu" "$PSScriptRoot\Cpu.iss"
    if ($LASTEXITCODE) { throw 'CPU setup failed' }
    if($Online -and (Get-ChildItem $out -Filter 'DeskLink-*.zip')){ throw 'Use an empty online output directory' }
    $options=@()
    if($Online){
        $stage=& "$PSScriptRoot\packs.ps1" -Payload $payload -Output $out -Version $version -Previous $Previous -Cpu $cpu
        $options+=("/DPacks=$stage")
    }
    & $Compiler @options /Qp "/O$out" "/DAppVersion=$version" "/DPayload=$payload" "$PSScriptRoot\DeskLink.iss"
    if ($LASTEXITCODE) { throw 'Inno Setup failed' }
    Get-FileHash (Join-Path $out 'DeskLink-Setup-x64.exe')
} finally {
    Pop-Location
}
