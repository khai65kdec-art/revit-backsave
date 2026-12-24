@echo off
rem BackVer installer. Plain text: everything it does is below. It only copies files, no admin rights.
rem   data\addin\Revit<year>  ->  %APPDATA%\Autodesk\Revit\Addins\<year>\RevitBackVer
rem                               for each Revit 2022 to 2027 on this PC
rem Option /silent: no waiting for a key. Exit code: 0 done, 1 error, 2 no Revit, 3 Revit must be closed,
rem 5 Windows has blocked the downloaded files.
rem Author: Nguyen Sy Khai
setlocal EnableExtensions DisableDelayedExpansion
title Install BackVer
set "SILENT="
if /i "%~1"=="/silent" set "SILENT=1"
set "DATA=%~dp0data"
set "ADDINS=%APPDATA%\Autodesk\Revit\Addins"
set "DLL=RevitBackVer.dll"
set "SYS=%SystemRoot%\System32"

echo.
if not exist "%DATA%\addin\RevitBackVer.addin" goto nodata

rem --- Which Revit years are here: the normal folder, or (Revit on another drive) the settings folder Revit makes.
set "YEARS="
for %%y in (2022 2023 2024 2025 2026 2027) do call :find %%y
if not defined YEARS goto norevit

rem --- Revit 2022 to 2024 do not load a DLL that Windows has marked as downloaded. Say so before changing anything.
set "MARKED="
for %%y in (%YEARS%) do call :checkmark %%y
if defined MARKED goto marked

echo   Installing BackVer for Revit%YEARS% ...
for %%y in (%YEARS%) do (
  call :install %%y
  if errorlevel 3 goto closed
  if errorlevel 1 goto failed
)

echo.
echo   Done. Start Revit and choose Always Load if it asks.
echo   You find the buttons in the BackVer tab.
echo   You can delete the downloaded files now.
call :wait
exit /b 0

rem ------------------------------------------------------------ steps

:find
if not exist "%DATA%\addin\Revit%1\%DLL%" exit /b 0
if exist "%ProgramFiles%\Autodesk\Revit %1\Revit.exe" set "YEARS=%YEARS% %1"& exit /b 0
if exist "%APPDATA%\Autodesk\Revit\Autodesk Revit %1\" set "YEARS=%YEARS% %1"
exit /b 0

:checkmark
if %1 GEQ 2025 exit /b 0
dir /r "%DATA%\addin\Revit%1\%DLL%" 2>nul | "%SYS%\find.exe" ":Zone.Identifier" >nul
if not errorlevel 1 set "MARKED=1"
exit /b 0

:install
set "SRC=%DATA%\addin\Revit%1\%DLL%"
set "DST=%ADDINS%\%1\RevitBackVer"
if not exist "%DST%\" mkdir "%DST%"
if not exist "%DST%\" exit /b 1
rem Revit keeps this DLL open while it runs.
:again
copy /y "%SRC%" "%DST%\%DLL%" >nul 2>nul
if not errorlevel 1 goto dllok
if defined SILENT exit /b 3
echo.
echo   Please save your work and close Revit %1, then press a key to go on.
pause >nul
goto again
:dllok
rem The add-in's former name (BackSave) must go, or Revit shows two tabs.
if exist "%ADDINS%\%1\RevitBackSave.addin" del "%ADDINS%\%1\RevitBackSave.addin"
if exist "%ADDINS%\%1\RevitBackSave\" rd /s /q "%ADDINS%\%1\RevitBackSave"
rem Last: from here on Revit loads it.
copy /y "%DATA%\addin\RevitBackVer.addin" "%ADDINS%\%1\RevitBackVer.addin" >nul
if errorlevel 1 exit /b 1
echo   Revit %1: installed
exit /b 0

:wait
if defined SILENT exit /b 0
echo.
echo   Press a key to close this window.
pause >nul
exit /b 0

rem ------------------------------------------------------------ endings without an installation

:nodata
echo   The "data" folder is not next to this file.
echo.
echo   Click Download at https://github.com/khai65kdec-art/revit-backver
echo   Right-click the zip, choose "Extract All...", then double-click Install-BackVer in the new folder.
call :wait
exit /b 1

:norevit
echo   Revit 2022 to 2027 was not found on this PC. Nothing was installed.
echo   If Revit is on another drive: open Revit once, then run this file again.
call :wait
exit /b 2

:marked
echo   Windows has marked these files as downloaded, and Revit 2022 to 2024 may refuse to load them.
echo   Nothing was installed yet. If you trust this download:
echo.
echo     1. Right-click the downloaded zip, choose Properties, tick "Unblock", press OK.
echo     2. Extract the zip again and double-click Install-BackVer in the new folder.
echo.
echo   No "Unblock" there, or not allowed on your PC? Ask your IT team.
call :wait
exit /b 5

:closed
echo   Revit is open and one file has to be replaced. Close Revit and run this file again.
exit /b 3

:failed
echo.
echo   Could not copy all files. Close Revit and run this file again.
call :wait
exit /b 1
