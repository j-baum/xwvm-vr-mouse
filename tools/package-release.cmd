@echo off
setlocal

set "REPO_ROOT=%~dp0.."
for %%I in ("%REPO_ROOT%") do set "REPO_ROOT=%%~fI"

set "EXPECTED_VERSION="
set "USE_BUNDLED_DLL=0"

:parse_args
if "%~1"=="" goto args_done
if /I "%~1"=="--use-bundled-dll" (
    if "%USE_BUNDLED_DLL%"=="1" goto usage
    set "USE_BUNDLED_DLL=1"
    shift /1
    goto parse_args
)
set "ARG=%~1"
if "%ARG:~0,1%"=="-" goto usage
if defined EXPECTED_VERSION goto usage
set "EXPECTED_VERSION=%~1"
shift /1
goto parse_args

:args_done
set "CSPROJ_PATH=%REPO_ROOT%\source\plugin\XwvmVrMouse.csproj"
set "BUILT_DLL=%REPO_ROOT%\source\plugin\bin\Release\netstandard2.1\XwvmVrMouse.dll"
set "BUNDLED_DLL=%REPO_ROOT%\plugin\BepInEx\plugins\XwvmVrMouse\XwvmVrMouse.dll"
set "DIST_DIR=%REPO_ROOT%\dist"
set "STAGE_PARENT=%TEMP%\XWVM-VR-Mouse-package"

where powershell.exe >nul 2>nul
if errorlevel 1 (
    echo powershell.exe was not found.
    exit /b 1
)

if not exist "%CSPROJ_PATH%" (
    echo Project file not found:
    echo "%CSPROJ_PATH%"
    exit /b 1
)

set "VERSION="
for /f "usebackq delims=" %%V in (`powershell.exe -NoProfile -Command "$v = @(([xml](Get-Content -Raw -LiteralPath $env:CSPROJ_PATH)).SelectNodes('/Project/PropertyGroup/Version'))[0]; if ($v) { $v.InnerText.Trim() }"`) do set "VERSION=%%V"
if not defined VERSION (
    echo Could not read ^<Version^> from:
    echo "%CSPROJ_PATH%"
    exit /b 1
)

if defined EXPECTED_VERSION (
    if not "%EXPECTED_VERSION%"=="%VERSION%" (
        echo Version mismatch: requested %EXPECTED_VERSION%, but source\plugin\XwvmVrMouse.csproj has %VERSION%.
        exit /b 1
    )
)

set "ARCHIVE_PATH=%DIST_DIR%\XWVM-VR-Mouse-%VERSION%.zip"
set "STAGE_DIR=%STAGE_PARENT%\XWVM-VR-Mouse-%VERSION%"

if "%USE_BUNDLED_DLL%"=="1" (
    set "TARGET_DLL=%BUNDLED_DLL%"
    if not exist "%BUNDLED_DLL%" (
        echo Bundled plugin not found:
        echo "%BUNDLED_DLL%"
        exit /b 1
    )
) else (
    set "TARGET_DLL=%BUILT_DLL%"
    if not exist "%BUILT_DLL%" (
        echo Built plugin not found:
        echo "%BUILT_DLL%"
        echo Run dotnet build first.
        exit /b 1
    )
)

set "DLL_VERSION="
for /f "usebackq delims=" %%V in (`powershell.exe -NoProfile -Command "$p = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($env:TARGET_DLL).ProductVersion; if ($p) { ($p -split '\+')[0].Trim() }"`) do set "DLL_VERSION=%%V"
if not defined DLL_VERSION (
    echo Could not read embedded version from:
    echo "%TARGET_DLL%"
    exit /b 1
)

if not "%DLL_VERSION%"=="%VERSION%" (
    echo Version mismatch: "%TARGET_DLL%" has version %DLL_VERSION%, but source\plugin\XwvmVrMouse.csproj has %VERSION%.
    echo Rebuild the plugin, and re-run tools\package-release.cmd to update the bundled DLL.
    exit /b 1
)

if "%USE_BUNDLED_DLL%"=="0" (
    copy /Y "%BUILT_DLL%" "%BUNDLED_DLL%" >nul
    if errorlevel 1 (
        echo Failed to copy the built plugin into the install layout.
        exit /b 1
    )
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
echo Usage: tools\package-release.cmd [VERSION] [--use-bundled-dll]
exit /b 1
