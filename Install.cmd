@echo off
rem BackSave installer: copies the add-in into every installed Revit version (2022-2027).
rem Close Revit before running. Run again after an update.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\install.ps1"
pause
