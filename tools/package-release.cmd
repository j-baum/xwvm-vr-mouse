@echo off
setlocal

if "%~1"=="" goto usage
if not "%~3"=="" goto usage

set "VERSION=%~1"
set "REPO_ROOT=%~dp0.."
for %%I in ("%REPO_ROOT%") do set "REPO_ROOT=%%~fI"

set "BUILT_DLL=%REPO_ROOT%\source\plugin\bin\Release\netstandard2.1\XwvmVrMouse.dll"
set "BUNDLED_DLL=%REPO_ROOT%\plugin\BepInEx\plugins\XwvmVrMouse\XwvmVrMouse.dll"
set "DIST_DIR=%REPO_ROOT%\dist"
set "ARCHIVE_PATH=%DIST_DIR%\XWVM-VR-Mouse-%VERSION%.zip"
set "STAGE_PARENT=%TEMP%\XWVM-VR-Mouse-package"
set "STAGE_DIR=%STAGE_PARENT%\XWVM-VR-Mouse-%VERSION%"

if /I "%~2"=="--use-bundled-dll" goto bundled_dll
if not "%~2"=="" goto usage

if not exist "%BUILT_DLL%" (
    echo Built plugin not found:
    echo "%BUILT_DLL%"
    echo Run dotnet build first.
    exit /b 1
)

copy /Y "%BUILT_DLL%" "%BUNDLED_DLL%" >nul
if errorlevel 1 (
    echo Failed to copy the built plugin into the install layout.
    exit /b 1
)

:bundled_dll
if not exist "%BUNDLED_DLL%" (
    echo Bundled plugin not found:
    echo "%BUNDLED_DLL%"
    exit /b 1
)

where tar.exe >nul 2>nul
if errorlevel 1 (
    echo tar.exe was not found. It is included with current versions of Windows.
    exit /b 1
)

if exist "%STAGE_PARENT%" rmdir /S /Q "%STAGE_PARENT%"
mkdir "%STAGE_DIR%"
if errorlevel 1 exit /b 1

xcopy /E /I /Q /Y "%REPO_ROOT%\plugin" "%STAGE_DIR%\plugin" >nul
if errorlevel 1 goto stage_failed

if not exist "%STAGE_DIR%\plugin\BepInEx\patchers" mkdir "%STAGE_DIR%\plugin\BepInEx\patchers"
if errorlevel 1 goto stage_failed

copy /Y "%REPO_ROOT%\README.md" "%STAGE_DIR%\README.md" >nul
if errorlevel 1 goto stage_failed

copy /Y "%REPO_ROOT%\THIRD_PARTY_NOTICES.md" "%STAGE_DIR%\THIRD_PARTY_NOTICES.md" >nul
if errorlevel 1 goto stage_failed

xcopy /E /I /Q /Y "%REPO_ROOT%\licenses" "%STAGE_DIR%\licenses" >nul
if errorlevel 1 goto stage_failed

if not exist "%DIST_DIR%" mkdir "%DIST_DIR%"
if exist "%ARCHIVE_PATH%" del /Q "%ARCHIVE_PATH%"

tar.exe -a -c -f "%ARCHIVE_PATH%" -C "%STAGE_PARENT%" "XWVM-VR-Mouse-%VERSION%"
if errorlevel 1 (
    echo Failed to create the release ZIP.
    rmdir /S /Q "%STAGE_PARENT%"
    exit /b 1
)

rmdir /S /Q "%STAGE_PARENT%"
echo Created %ARCHIVE_PATH%
exit /b 0

:stage_failed
echo Failed to assemble the release files.
rmdir /S /Q "%STAGE_PARENT%"
exit /b 1

:usage
echo Usage: tools\package-release.cmd VERSION
exit /b 1
