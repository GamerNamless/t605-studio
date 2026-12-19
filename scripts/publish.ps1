param(
    [string]$Runtime = 'win-x64'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'dist'
$app = Join-Path $out 'app-v3'
New-Item -ItemType Directory -Force -Path $out | Out-Null

# The standalone self-contained EXE is intentionally not shipped anymore:
# it is unsigned and triggers SmartScreen on other machines.
$oldExe = Join-Path $out 'T605Driver.exe'
if (Test-Path -LiteralPath $oldExe) { Remove-Item -LiteralPath $oldExe -Force }
if (Test-Path -LiteralPath $app) { Remove-Item -LiteralPath $app -Recurse -Force }

$publishArgs = @(
    'publish', (Join-Path $root 'src\T605.Driver\T605.Driver.csproj'),
    '-c', 'Release', '-r', $Runtime, '--self-contained', 'false',
    '-p:PublishSingleFile=false', '-p:DebugType=None', '-p:DebugSymbols=false',
    '-o', $app
)
dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Launchers call Microsoft-signed dotnet.exe with T605Driver.dll. The unsigned
# apphost next to the DLL is not needed and is removed to avoid confusion.
$appHost = Join-Path $app 'T605Driver.exe'
if (Test-Path -LiteralPath $appHost) { Remove-Item -LiteralPath $appHost -Force }

Copy-Item -LiteralPath (Join-Path $root 'launcher\T605 Studio.vbs') -Destination (Join-Path $out 'T605 Studio.vbs') -Force
Copy-Item -LiteralPath (Join-Path $root 'launcher\T605Driver.cmd') -Destination (Join-Path $out 'T605Driver.cmd') -Force
Write-Host "Published: $(Join-Path $out 'T605 Studio.vbs')"
