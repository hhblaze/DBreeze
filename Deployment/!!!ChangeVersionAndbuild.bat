@echo off
setlocal
if not defined DBREEZE_DOTNET if exist "%ProgramFiles%\dotnet\dotnet.exe" set "DBREEZE_DOTNET=%ProgramFiles%\dotnet\dotnet.exe"
if not defined DBREEZE_DOTNET set "DBREEZE_DOTNET=dotnet.exe"
rem Rebuild the Debug deployer so a stale executable cannot skip new targets.
"%DBREEZE_DOTNET%" msbuild "%~dp0Deployer\Deployer\Deployer.csproj" -t:Build -p:Configuration=Debug -v:minimal
if errorlevel 1 goto failed
"%~dp0Deployer\Deployer\bin\Debug\Deployer.exe" "1.148.2026.1225"
if errorlevel 1 goto failed
call "%~dp0Nuspec\!!!Build.bat"
if errorlevel 1 goto failed
echo Done...
pause >nul
exit /b 0

:failed
echo DBreeze deployment failed.
pause >nul
exit /b 1
