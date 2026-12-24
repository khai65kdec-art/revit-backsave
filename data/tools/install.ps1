# Installs RevitBackVer for each Revit version found on this computer.
$root = Split-Path -Parent $PSScriptRoot
$releases = Join-Path $root 'releases'
if (Get-Process Revit -ErrorAction SilentlyContinue) {
    Write-Host 'Please close Revit first, then run Install-BackVer again.' -ForegroundColor Yellow
    exit 1
}
# Files downloaded from the internet are marked as blocked; .NET refuses to load a blocked DLL.
Get-ChildItem -Path $root -Recurse -File | Unblock-File -ErrorAction SilentlyContinue
$done = 0
foreach ($v in 2022..2027) {
    $exe = "C:\Program Files\Autodesk\Revit $v\Revit.exe"
    $zip = Join-Path $releases "RevitBackVer_$v.zip"
    if (-not (Test-Path $exe) -or -not (Test-Path $zip)) { continue }
    $target = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$v"
    New-Item -ItemType Directory -Force -Path $target | Out-Null
    # Remove the add-in's former name (BackSave) so Revit does not show two tabs.
    Remove-Item -Path (Join-Path $target 'RevitBackSave.addin') -Force -ErrorAction SilentlyContinue
    Remove-Item -Path (Join-Path $target 'RevitBackSave') -Recurse -Force -ErrorAction SilentlyContinue
    Expand-Archive -Path $zip -DestinationPath $target -Force
    Get-ChildItem -Path $target -Filter 'RevitBackVer*' | Unblock-File -ErrorAction SilentlyContinue
    Write-Host "Revit $v : installed to $target" -ForegroundColor Green
    $done++
}
if ($done -eq 0) { Write-Host 'No supported Revit version (2022-2027) was found.' -ForegroundColor Yellow }
else { Write-Host 'Done. Start Revit and choose "Always Load" when asked about BackVer.' }
