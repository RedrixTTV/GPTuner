@echo off
rem Copy this file to sign.local.bat (ignored by git) and fill in your certificate.
rem build.bat calls it once for GPUClocksmith.exe, and Inno Setup calls it for the installer and uninstaller.
rem %1 is the file to sign.
rem
rem Needs signtool.exe from the Windows SDK (winget install Microsoft.WindowsSDK.10.0.26100)
rem and your certificate available to Windows: for a Certum cloud certificate, SimplySign Desktop
rem must be running and connected; for a USB token, the token must be plugged in.

set SIGNTOOL=signtool.exe
rem If signtool isn't on PATH, point at it, for example:
rem set SIGNTOOL="%ProgramFiles(x86)%\Windows Kits\10\bin\10.0.26100.0\x64\signtool.exe"

rem The subject name of your certificate as Windows shows it (certmgr.msc > Personal > Certificates).
set CERT_NAME=Open Source Developer, Your Name

rem The timestamp server of the authority that issued your certificate (this one is Certum's).
set TIMESTAMP=http://time.certum.pl

%SIGNTOOL% sign /n "%CERT_NAME%" /fd SHA256 /tr %TIMESTAMP% /td SHA256 /d "GPU Clocksmith" /du "https://github.com/RedrixTTV/GPU-Clocksmith" %1
exit /b %errorlevel%
