#!/usr/bin/env bash
# Make the download package in dist/package: Install-BackVer.bat and one "data" folder.
# Uses the add-in zips already in releases/ (run tools/build.sh first after a code change).
# The content of dist/package is what the "download" branch holds.
set -e
cd "$(dirname "$0")/.."
out=dist/package
rm -rf "$out"
mkdir -p "$out/data/tools" "$out/data/releases" "$out/data/web" "$out/data/docs"
cp Install-BackVer.bat "$out/"
cp tools/install.ps1 "$out/data/tools/"
cp releases/RevitBackVer_*.zip "$out/data/releases/"
cp web/index.html web/favicon.png "$out/data/web/"
cp docs/DETAILS.md docs/CHANGELOG.md LICENSE "$out/data/docs/"
find "$out" -type f | sort
