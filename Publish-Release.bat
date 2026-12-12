@echo off
title WinGovernor - Universal Release Publisher
cd /d "%~dp0"

echo ======================================================================
echo    WinGovernor — Universal Standalone Release Publisher
echo    Target: Windows 10 ^& Windows 11 (64-bit x64 ^& 32-bit x86, .NET 10 LTS)
echo ======================================================================
echo.
echo [*] Publishing self-contained single-file binary for win-x64...
dotnet publish "%~dp0WinGovernor.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o "%~dp0bin\Publish\win-x64" %*

if %errorlevel% neq 0 (
    echo.
    echo [ERROR] win-x64 publish failed! Please ensure .NET 10 SDK is installed.
    pause
    exit /b %errorlevel%
)

rem The in-app updater refuses any release without this checksum asset.
powershell -NoProfile -Command "(Get-FileHash -Algorithm SHA256 '%~dp0bin\Publish\win-x64\WinGovernor.exe').Hash.ToLower() | Set-Content -NoNewline -Encoding ascii '%~dp0bin\Publish\win-x64\WinGovernor.exe.sha256'"
if %errorlevel% neq 0 (
    echo [ERROR] Could not write WinGovernor.exe.sha256.
    pause
    exit /b 1
)

echo.
echo [*] Publishing self-contained single-file binary for win-x86...
dotnet publish "%~dp0WinGovernor.csproj" -c Release -r win-x86 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o "%~dp0bin\Publish\win-x86" %*

if %errorlevel% neq 0 (
    echo.
    echo [ERROR] win-x86 publish failed! Please ensure .NET 10 SDK is installed.
    pause
    exit /b %errorlevel%
)

move /y "%~dp0bin\Publish\win-x86\WinGovernor.exe" "%~dp0bin\Publish\win-x86\WinGovernor-x86.exe" >nul
if %errorlevel% neq 0 (
    echo [ERROR] Could not rename win-x86 output to WinGovernor-x86.exe.
    pause
    exit /b 1
)

powershell -NoProfile -Command "(Get-FileHash -Algorithm SHA256 '%~dp0bin\Publish\win-x86\WinGovernor-x86.exe').Hash.ToLower() | Set-Content -NoNewline -Encoding ascii '%~dp0bin\Publish\win-x86\WinGovernor-x86.exe.sha256'"
if %errorlevel% neq 0 (
    echo [ERROR] Could not write WinGovernor-x86.exe.sha256.
    pause
    exit /b 1
)

echo.
echo ======================================================================
echo  [SUCCESS] Standalone Windows 10 / 11 executables ready:
echo  - x64: "%~dp0bin\Publish\win-x64\WinGovernor.exe"
echo  - x86: "%~dp0bin\Publish\win-x86\WinGovernor-x86.exe"
echo ======================================================================
echo.
echo To publish, push a tag vX.Y.Z that matches ^<Version^> in WinGovernor.csproj.
echo GitHub Actions then builds, tests and uploads the exe and its checksum.
echo.
echo This standalone binary can be copied to ANY Windows 10 or 11 PC and run
echo without installing any .NET runtimes or extra dependencies.
echo.
pause
exit /b 0
