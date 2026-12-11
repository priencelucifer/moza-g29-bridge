#!/bin/sh
# Builds the Linux release: dist/moza-g29-bridge-<version>-linux-x64.tar.gz
# Self-contained, so the PC it runs on needs no .NET. Run from anywhere on a Linux PC with the .NET SDK.
set -eu
export AVALONIA_TELEMETRY_OPTOUT=1 DOTNET_CLI_TELEMETRY_OPTOUT=1  # no build telemetry
repo=$(cd "$(dirname "$0")/../.." && pwd)
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$repo/App/MozaG29Bridge.App.csproj" | head -n 1)
name=moza-g29-bridge-$version-linux-x64
stage=$repo/dist/stage/$name

rm -rf "$repo/dist/stage"
mkdir -p "$stage"
dotnet publish "$repo/App" -c Release -r linux-x64 --self-contained -p:DebugType=none -o "$stage/app"
# The G29 profile is never shipped (its source is "all rights reserved"); Linux doesn't need it
rm -rf "$stage/app/profiles"
find "$stage/app" -name '*.pdb' -delete
cp "$repo/packaging/linux/install.sh" "$repo/packaging/linux/uninstall.sh" \
   "$repo/packaging/linux/moza-g29-bridge.desktop.in" "$repo/packaging/linux/moza-g29-bridge.svg" "$stage/"
cp "$repo/App/Assets/icon.png" "$stage/moza-g29-bridge.png"
# The public repo's address (packaging/repo-url.txt) goes into the download's README.txt
sed "s#@REPO_URL@#$(cat "$repo/packaging/repo-url.txt")#" "$repo/packaging/linux/README.txt" > "$stage/README.txt"
"$repo/packaging/collect-licenses.sh" "$stage/licenses" linux
chmod +x "$stage/install.sh" "$stage/uninstall.sh" "$stage/app/MozaG29Bridge"
tar -C "$repo/dist/stage" -czf "$repo/dist/$name.tar.gz" "$name"
echo "Built dist/$name.tar.gz"
