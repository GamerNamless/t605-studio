param(
    [switch]$Test
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
dotnet build (Join-Path $root 'T605-Driver.sln') -c Release --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if ($Test) {
    dotnet run --project (Join-Path $root 'tests\T605.SelfTest\T605.SelfTest.csproj') -c Release --no-build -- --all
}
