#!/usr/bin/env bash
# Build the add-in for every supported Revit version. Output: dist/RevitBackSave_<ver>.zip
set -e
cd "$(dirname "$0")"
mkdir -p dist
for v in ${@:-2022 2023 2024 2025 2026 2027}; do
  dotnet build addin/RevitBackSave.csproj -c Release -p:RevitVersion=$v -nologo -v q
  out=dist/stage_$v; rm -rf $out; mkdir -p $out/RevitBackSave
  cp build/bin/$v/RevitBackSave.dll $out/RevitBackSave/
  cp addin/RevitBackSave.addin $out/
  (cd $out && rm -f ../RevitBackSave_$v.zip && zip -qr ../RevitBackSave_$v.zip .)
  rm -rf $out
done
ls -la dist
