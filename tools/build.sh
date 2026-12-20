#!/usr/bin/env bash
# Build the add-in for each Revit version and write releases/RevitBackVer_<ver>.zip
# Usage: tools/build.sh            (all versions)
#        tools/build.sh 2023 2026  (some versions)
set -e
cd "$(dirname "$0")/.."
mkdir -p releases
for v in ${@:-2022 2023 2024 2025 2026 2027}; do
  dotnet build src/RevitBackVer.csproj -c Release -p:RevitVersion=$v -nologo -v q
  stage=build/stage_$v; rm -rf "$stage"; mkdir -p "$stage/RevitBackVer"
  cp build/bin/$v/RevitBackVer.dll "$stage/RevitBackVer/"
  cp src/RevitBackVer.addin "$stage/"
  (cd "$stage" && rm -f "../../releases/RevitBackVer_$v.zip" && zip -qr "../../releases/RevitBackVer_$v.zip" .)
  rm -rf "$stage"
done
ls -la releases
