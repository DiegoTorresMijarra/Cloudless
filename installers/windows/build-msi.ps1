# Publishes the Windows agent and builds its per-user MSI with the WiX tool of .config/dotnet-tools.json. Windows only.
# A release build passes the minisign public key; without one the build says "-test" in its name and can never be taken for a release.
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$')][string]$Version,
    [Parameter(Mandatory)][string]$Output,
    [string]$PublicKey = $env:AgentSigningPublicKey,
    [switch]$TestBuild
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Invoke-Checked([string]$what, [scriptblock]$command) {
    & $command
    if ($LASTEXITCODE -ne 0) { throw "$what failed with exit code $LASTEXITCODE" }
}

$suffix = ''
if ($TestBuild) {
    $PublicKey = ''
    $suffix = '-test'
}
elseif ($PublicKey -notmatch '^RW[A-Za-z0-9+/]{54}$') {
    throw 'A release needs -PublicKey (or AgentSigningPublicKey) with a minisign public key; use -TestBuild otherwise.'
}

$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
$publish = Join-Path $Output "publish-$Version"
New-Item -ItemType Directory -Force $Output | Out-Null
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }

Push-Location $root
try {
    Invoke-Checked 'dotnet publish' {
        dotnet publish src/Agents/DeviceCloud.Agent.Pc/DeviceCloud.Agent.Pc.csproj -c Release -r win-x64 --self-contained true `
            "-p:Version=$Version" "-p:AgentSigningPublicKey=$PublicKey" -p:DebugType=none -o $publish
    }
    Invoke-Checked 'dotnet tool restore' { dotnet tool restore }
    # Windows Installer only compares three numbers: a pre-release has the version of its release.
    $msiVersion = $Version.Split('-')[0]
    $msi = Join-Path $Output "devicecloud-agent-$Version$suffix-x64.msi"
    Invoke-Checked 'wix build' {
        dotnet wix build "$PSScriptRoot/Package.wxs" -arch x64 -d "Version=$msiVersion" -d "TestBuild=$([int][bool]$TestBuild)" -bindpath "publish=$publish" `
            -bindpath $PSScriptRoot -pdbtype none -o $msi
    }
    Write-Host "Built $msi"
}
finally {
    Pop-Location
}
