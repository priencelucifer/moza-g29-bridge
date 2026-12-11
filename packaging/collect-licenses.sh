#!/bin/sh
# Copies the license files of the parts the app ships with into a "licenses" folder.
# Usage: collect-licenses.sh <destination folder> <linux|windows>
# Run after `dotnet publish`, so the NuGet packages are in the local cache.
set -eu
dest=$1
os=$2
repo=$(cd "$(dirname "$0")/.." && pwd)
pkgs=$(dotnet nuget locals global-packages --list | sed 's/^global-packages: *//')

mkdir -p "$dest"

# Newest cached version of a package
pkg() { ls -d "$pkgs/$1"/*/ 2>/dev/null | sort -V | tail -n 1; }

copy() {  # copy <package> <file in package> <name in licenses/>
    dir=$(pkg "$1")
    if [ -n "$dir" ] && [ -f "$dir/$2" ]; then
        cp "$dir/$2" "$dest/$3"
    else
        echo "warning: $1/$2 not found in the NuGet cache" >&2
    fi
}

cp "$repo/THIRD-PARTY-NOTICES.md" "$dest/"
cp "$repo/LICENSE" "$dest/LICENSE.txt"
copy skiasharp LICENSE.txt SkiaSharp-LICENSE.txt
copy harfbuzzsharp LICENSE.txt HarfBuzzSharp-LICENSE.txt

if [ "$os" = windows ]; then
    copy microsoft.netcore.app.runtime.win-x64 LICENSE.TXT dotnet-LICENSE.txt
    copy microsoft.netcore.app.runtime.win-x64 THIRD-PARTY-NOTICES.TXT dotnet-THIRD-PARTY-NOTICES.txt
    copy microsoft.windowsdesktop.app.runtime.win-x64 LICENSE dotnet-windowsdesktop-LICENSE.txt
    copy skiasharp.nativeassets.win32 THIRD-PARTY-NOTICES.txt SkiaSharp-native-THIRD-PARTY-NOTICES.txt
    copy harfbuzzsharp.nativeassets.win32 THIRD-PARTY-NOTICES.txt HarfBuzzSharp-native-THIRD-PARTY-NOTICES.txt
    copy avalonia.angle.windows.natives LICENSE ANGLE-LICENSE.txt
    cp "$repo/lib/LICENSE-HIDMaestro.txt" "$dest/HIDMaestro-LICENSE.txt"
else
    copy microsoft.netcore.app.runtime.linux-x64 LICENSE.TXT dotnet-LICENSE.txt
    copy microsoft.netcore.app.runtime.linux-x64 THIRD-PARTY-NOTICES.TXT dotnet-THIRD-PARTY-NOTICES.txt
    copy skiasharp.nativeassets.linux THIRD-PARTY-NOTICES.txt SkiaSharp-native-THIRD-PARTY-NOTICES.txt
    copy harfbuzzsharp.nativeassets.linux THIRD-PARTY-NOTICES.txt HarfBuzzSharp-native-THIRD-PARTY-NOTICES.txt
fi
