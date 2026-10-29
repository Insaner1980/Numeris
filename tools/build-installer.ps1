[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version = '1.0.0',
    [string]$IsccPath
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot

if (-not $IsccPath) {
    $compilerCandidates = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 7\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 7\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe')
    )
    $IsccPath = $compilerCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if (-not $IsccPath -or -not (Test-Path -LiteralPath $IsccPath)) {
    throw 'Install Inno Setup 7 or pass -IsccPath pointing to ISCC.exe.'
}

# A fresh publish directory prevents removed files from entering later installers.
$outputDir = Join-Path $repoRoot "reports\installer\$Version-$(Get-Date -Format 'yyyyMMdd-HHmmss-fff')"
$publishDir = Join-Path $outputDir 'publish'
New-Item -ItemType Directory -Path $outputDir | Out-Null

& dotnet publish (Join-Path $repoRoot 'Numeris\Numeris.csproj') `
    -c Release -r win-x64 -p:Platform=x64 --self-contained true `
    -p:WindowsAppSDKSelfContained=true -p:PublishSingleFile=false -p:PublishTrimmed=false `
    "-p:Version=$Version" "-p:FileVersion=$Version.0" -o $publishDir
if ($LASTEXITCODE -ne 0) {
    throw "Publishing Numeris failed (exit $LASTEXITCODE)."
}

& (Join-Path $PSScriptRoot 'test-publish.ps1') -PublishDir $publishDir

& $IsccPath "/DAppVersion=$Version" "/DPublishDir=$publishDir" "/DInstallerOutputDir=$outputDir" `
    (Join-Path $repoRoot 'installer\Numeris.iss')
if ($LASTEXITCODE -ne 0) {
    throw "Building the installer failed (exit $LASTEXITCODE)."
}

$installer = Join-Path $outputDir "Numeris-$Version-Setup-x64.exe"
if (-not (Test-Path -LiteralPath $installer)) {
    throw 'The installer compiler did not produce the expected file.'
}
Write-Host "Installer: $installer"
