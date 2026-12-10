@echo off
rem Starts the Boratio server (development mode). Extra arguments are passed on,
rem e.g.  start.cmd --urls http://0.0.0.0:8080
setlocal
cd /d "%~dp0"

rem Prefer a .NET SDK installed into the user profile (no admin rights needed), if present.
if not exist "%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe" goto run
set "DOTNET_ROOT=%LOCALAPPDATA%\Microsoft\dotnet"
set "PATH=%LOCALAPPDATA%\Microsoft\dotnet;%PATH%"

:run
dotnet run --project src\Boratio.Server %*
