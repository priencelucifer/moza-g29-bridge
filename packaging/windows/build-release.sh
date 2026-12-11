#!/bin/sh
# Builds the Windows release: dist/moza-g29-bridge-<version>-windows-x64.zip
# Self-contained, so the PC it runs on needs no .NET. Needs the .NET 10 SDK and `zip`.
# Runs on Linux too: the Windows build is cross-compiled, and the exe still gets its
# Administrator manifest and icon.
set -eu
export AVALONIA_TELEMETRY_OPTOUT=1 DOTNET_CLI_TELEMETRY_OPTOUT=1  # no build telemetry
repo=$(cd "$(dirname "$0")/../.." && pwd)
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$repo/App/MozaG29Bridge.App.csproj" | head -n 1)
name=moza-g29-bridge-$version-windows-x64
stage=$repo/dist/stage-win/$name

rm -rf "$repo/dist/stage-win" "$repo/dist/$name.zip"
mkdir -p "$stage"
dotnet publish "$repo/App" -c Release -r win-x64 --self-contained \
    -p:OS=Windows_NT -p:EnableWindowsTargeting=true -p:DebugType=none -o "$stage"
# NuGet packages put native debug symbols (.pdb, about 100 MB) next to their DLLs; users don't need them
find "$stage" -name '*.pdb' -delete
# The G29 profile is never shipped (its source is "all rights reserved"); the app downloads it on the user's PC
rm -rf "$stage/profiles"
# The public repo's address (packaging/repo-url.txt) goes into the download's README.txt
sed "s#@REPO_URL@#$(cat "$repo/packaging/repo-url.txt")#" "$repo/packaging/windows/README.txt" > "$stage/README.txt"
"$repo/packaging/collect-licenses.sh" "$stage/licenses" windows
(cd "$repo/dist/stage-win" && zip -qr -9 "$repo/dist/$name.zip" "$name")
echo "Built dist/$name.zip"
