@echo off
rem Keep the console window open so messages are visible when double-clicked.
setlocal EnableExtensions
pushd "%~dp0"
if errorlevel 1 exit /b 1

rem Locate GitHub CLI (gh): try PATH first, then common install locations.
set "GH="
for /f "delims=" %%g in ('where gh 2^>nul') do set "GH=%%g"
if "%GH%"=="" if exist "C:\Program Files\GitHub CLI\gh.exe" set "GH=C:\Program Files\GitHub CLI\gh.exe"
if "%GH%"=="" if exist "C:\Program Files (x86)\GitHub CLI\gh.exe" set "GH=C:\Program Files (x86)\GitHub CLI\gh.exe"
if "%GH%"=="" (
  echo GitHub CLI ^(gh^) is required. Install it and run "gh auth login".
  goto fail
)
echo Using gh: %GH%
"%GH%" auth status >nul 2>nul
if errorlevel 1 (
  echo Not logged in to GitHub. Run: "%GH%" auth login
  goto fail
)

if not exist "out\Info.json" (
  echo out\Info.json not found. Build the mod first.
  goto fail
)

for /f "usebackq delims=" %%i in (`powershell -NoProfile -Command "(Get-Content -Raw -Encoding UTF8 -LiteralPath 'Info.json' | ConvertFrom-Json).Id"`) do set "MOD_ID=%%i"
for /f "usebackq delims=" %%i in (`powershell -NoProfile -Command "(Get-Content -Raw -Encoding UTF8 -LiteralPath 'Info.json' | ConvertFrom-Json).Version"`) do set "CURRENT_VERSION=%%i"
if "%MOD_ID%"=="" set "MOD_ID=ADOFAI.EditorTweaks.ChartRendering.Replay"
if "%CURRENT_VERSION%"=="" set "CURRENT_VERSION=0.0.0"

echo.
set /p "VERSION=Release version [%CURRENT_VERSION%]: "
if "%VERSION%"=="" set "VERSION=%CURRENT_VERSION%"
if /i "%VERSION:~0,1%"=="v" set "VERSION=%VERSION:~1%"
if "%VERSION%"=="" (
  echo Version cannot be empty.
  goto fail
)

rem Keep Info.json's version in sync with the release version. When it differs, commit
rem the bump and push it before publishing the release.
if "%VERSION%"=="%CURRENT_VERSION%" goto version_ready

echo.
echo Info.json version is %CURRENT_VERSION%; updating to %VERSION%, committing and pushing...
powershell -NoProfile -ExecutionPolicy Bypass -File "scripts\UpdateInfoVersion.ps1" -InfoPath "Info.json" -Version "%VERSION%"
if errorlevel 1 goto fail
git add -- "Info.json"
if errorlevel 1 goto fail
git commit -m "Release version %VERSION%" -- "Info.json"
if errorlevel 1 goto fail
git push
if errorlevel 1 goto fail

:version_ready
rem The release zip is built from out\; make sure its Info.json also carries this version.
set "OUT_VERSION="
for /f "usebackq delims=" %%i in (`powershell -NoProfile -Command "(Get-Content -Raw -Encoding UTF8 -LiteralPath 'out\Info.json' | ConvertFrom-Json).Version"`) do set "OUT_VERSION=%%i"
if not "%OUT_VERSION%"=="%VERSION%" (
  powershell -NoProfile -ExecutionPolicy Bypass -File "scripts\UpdateInfoVersion.ps1" -InfoPath "out\Info.json" -Version "%VERSION%"
  if errorlevel 1 goto fail
)

rem Drop the common ADOFAI.EditorTweaks. prefix from the release asset name.
set "PACKAGE_NAME=%MOD_ID:ADOFAI.EditorTweaks.=%"
if "%PACKAGE_NAME%"=="" set "PACKAGE_NAME=%MOD_ID%"
set "ZIP=Build\%PACKAGE_NAME%-%VERSION%.zip"
if not exist "Build" mkdir "Build"

echo.
echo Compressing out to %ZIP% ...
powershell -NoProfile -ExecutionPolicy Bypass -Command "Compress-Archive -Path (Join-Path (Get-Location) 'out\*') -DestinationPath (Join-Path (Get-Location) '%ZIP%') -Force"
if errorlevel 1 goto fail

"%GH%" release view "%VERSION%" >nul 2>nul
if not errorlevel 1 (
  echo Release %VERSION% already exists. Use a new version.
  goto fail
)

echo.
echo Publishing GitHub Release %VERSION% ...
"%GH%" release create "%VERSION%" "%ZIP%" --target main --title "%PACKAGE_NAME% %VERSION%" --generate-notes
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
