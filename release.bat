@echo off
setlocal EnableExtensions
pushd "%~dp0"
if errorlevel 1 exit /b 1

where gh >nul 2>nul
if errorlevel 1 (
  echo GitHub CLI (gh) is required. Install it and run "gh auth login".
  goto fail
)

if not exist "out\Info.json" (
  echo out\Info.json not found. Build the mod first.
  goto fail
)

for /f "usebackq delims=" %%i in (`powershell -NoProfile -Command "(Get-Content -Raw -LiteralPath 'out\Info.json' | ConvertFrom-Json).Id"`) do set "MOD_ID=%%i"
for /f "usebackq delims=" %%i in (`powershell -NoProfile -Command "(Get-Content -Raw -LiteralPath 'out\Info.json' | ConvertFrom-Json).Version"`) do set "DEFAULT_VERSION=%%i"

if "%MOD_ID%"=="" set "MOD_ID=ADOFAI.EditorTweaks.ChartRendering.Replay"

echo.
set /p "VERSION=Release version [%DEFAULT_VERSION%]: "
if "%VERSION%"=="" set "VERSION=%DEFAULT_VERSION%"
if /i "%VERSION:~0,1%"=="v" set "VERSION=%VERSION:~1%"
if "%VERSION%"=="" (
  echo Version cannot be empty.
  goto fail
)

set "ZIP=Build\%MOD_ID%-%VERSION%.zip"
if not exist "Build" mkdir "Build"

echo.
echo Compressing out to %ZIP% ...
powershell -NoProfile -ExecutionPolicy Bypass -Command "Compress-Archive -Path (Join-Path (Get-Location) 'out\*') -DestinationPath (Join-Path (Get-Location) '%ZIP%') -Force"
if errorlevel 1 goto fail

gh release view "%VERSION%" >nul 2>nul
if not errorlevel 1 (
  echo Release %VERSION% already exists. Use a new version.
  goto fail
)

echo.
echo Publishing GitHub Release %VERSION% ...
gh release create "%VERSION%" "%ZIP%" --target main --title "%MOD_ID% %VERSION%" --generate-notes
if errorlevel 1 goto fail

echo.
echo Release published: %VERSION%
echo Asset: %ZIP%
goto done

:fail
echo.
echo Release failed.
popd
pause
exit /b 1

:done
popd
pause
exit /b 0