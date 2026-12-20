#!/usr/bin/env bash
# Build the add-in for each Revit version and write releases/RevitBackSave_<ver>.zip
# Usage: tools/build.sh            (all versions)
#        tools/build.sh 2023 2026  (some versions)
set -e
cd "$(dirname "$0")/.."
mkdir -p releases
for v in ${@:-2022 2023 2024 2025 2026 2027}; do
  dotnet build src/RevitBackSave.csproj -c Release -p:RevitVersion=$v -nologo -v q
  stage=build/stage_$v; rm -rf "$stage"; mkdir -p "$stage/RevitBackSave"
  cp build/bin/$v/RevitBackSave.dll "$stage/RevitBackSave/"
  cp src/RevitBackSave.addin "$stage/"
  (cd "$stage" && rm -f "../../releases/RevitBackSave_$v.zip" && zip -qr "../../releases/RevitBackSave_$v.zip" .)
  rm -rf "$stage"
done
ls -la releases
