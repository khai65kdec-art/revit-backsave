@echo off
rem BackVer installer: copies the add-in into every installed Revit version (2022-2027). No admin rights.
rem Everything it does is in tools\install.ps1 (in the downloaded package: data\tools\install.ps1).
rem Close Revit before running. Run again after an update.
title Install BackVer
set "SCRIPT=%~dp0data\tools\install.ps1"
if not exist "%SCRIPT%" set "SCRIPT=%~dp0tools\install.ps1"
if not exist "%SCRIPT%" goto nodata
powershell -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT%"
pause
exit /b

:nodata
echo The "data" folder is missing. Right-click the zip, choose Extract All,
echo then double-click Install-BackVer in the new folder.
pause
exit /b 1
