@echo off
setlocal
pushd "%~dp0"
if errorlevel 1 exit /b 1

echo Building ADOFAI.EditorTweaks.ChartRendering.Replay release package...
dotnet build "ADOFAI.EditorTweaks.ChartRendering.Replay.csproj" -c Release /p:CreateModPackage=true /p:BumpModVersion=false
set "EXIT_CODE=%ERRORLEVEL%"

if "%EXIT_CODE%"=="0" (
  echo Release build complete.
) else (
  echo Release build failed with exit code %EXIT_CODE%.
)

echo.
pause

popd
exit /b %EXIT_CODE%
