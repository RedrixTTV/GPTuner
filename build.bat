@echo off
setlocal
rem Builds GPUClocksmith.exe and the installer.
rem Needs: .NET 8 SDK  (winget install Microsoft.DotNet.SDK.8)
rem        Inno Setup 6 (winget install JRSoftware.InnoSetup)  - only for the installer
cd /d "%~dp0"
rem The version comes from version.txt (bump.bat changes it).
set /p VERSION=<version.txt
for /f "tokens=* delims= " %%v in ("%VERSION%") do set VERSION=%%v

echo === Building GPUClocksmith.exe ===
if exist publish rmdir /s /q publish
rem Self-contained: the exe runs on any Windows 10/11 PC without installing .NET.
dotnet publish GPUClocksmith.csproj -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true ^
  -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:Version=%VERSION% -o publish
if errorlevel 1 goto :fail

rem Optional code signing: create sign.local.bat from sign.example.bat (see SIGNING.md). Without it the
rem build is unsigned, exactly as before.
set SIGN=
if exist sign.local.bat set SIGN=1
if not defined SIGN goto :signed
echo.
echo === Signing GPUClocksmith.exe ===
call sign.local.bat "%~dp0publish\GPUClocksmith.exe"
if errorlevel 1 goto :fail
:signed

echo.
echo === Building installer ===
set ISCC=
if exist "%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe" set "ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe"
if exist "%ProgramFiles%\Inno Setup 6\ISCC.exe" set "ISCC=%ProgramFiles%\Inno Setup 6\ISCC.exe"
if exist "%LocalAppData%\Programs\Inno Setup 6\ISCC.exe" set "ISCC=%LocalAppData%\Programs\Inno Setup 6\ISCC.exe"
if not defined ISCC (
  echo Inno Setup 6 was not found, so only the app was built: publish\GPUClocksmith.exe
  echo To also build the installer, run:  winget install JRSoftware.InnoSetup
  echo and then run build.bat again.
  goto :done
)
rem $q is Inno Setup's quote character and $f the file it signs (the installer, then the uninstaller).
if not defined SIGN goto :unsignedsetup
"%ISCC%" /Q /DAppVersion=%VERSION% /DSign "/Ssigncmd=cmd /c call $q%~dp0sign.local.bat$q $f" installer\GPUClocksmith.iss
if errorlevel 1 goto :fail
goto :setupdone
:unsignedsetup
"%ISCC%" /Q /DAppVersion=%VERSION% installer\GPUClocksmith.iss
if errorlevel 1 goto :fail
:setupdone
echo.
echo Installer ready: dist\GPU-Clocksmith-Setup-%VERSION%.exe
goto :done

:fail
echo.
echo Build failed. See the errors above.
pause
exit /b 1

:done
pause
