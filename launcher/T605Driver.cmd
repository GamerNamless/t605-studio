@echo off
setlocal
set "DOTNET=%ProgramFiles%\dotnet\dotnet.exe"
if not exist "%DOTNET%" set "DOTNET=dotnet"
start "" /min "%DOTNET%" "%~dp0app-v3\T605Driver.dll" %*
endlocal
