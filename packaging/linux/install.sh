#!/bin/sh
# Installs MOZA G29 Bridge for the current user: no password needed.
# The app goes to ~/.local/share/moza-g29-bridge and appears in your app menu.
# The bridge itself asks for your password later, when it needs it (setup and Start).
set -eu

here=$(cd "$(dirname "$0")" && pwd)
data=${XDG_DATA_HOME:-$HOME/.local/share}
dest=$data/moza-g29-bridge

if [ ! -x "$here/app/MozaG29Bridge" ]; then
    echo "Can't find app/MozaG29Bridge next to this script. Run it from the unpacked folder." >&2
    exit 1
fi
case $(uname -m) in
    x86_64|amd64) ;;
    *) echo "This build is for 64-bit Intel/AMD PCs (x86_64); this PC is $(uname -m)." >&2; exit 1 ;;
esac

echo "Installing MOZA G29 Bridge to $dest"
rm -rf "$dest"
mkdir -p "$dest" "$data/applications" "$data/icons/hicolor/256x256/apps" "$data/icons/hicolor/scalable/apps"
cp -R "$here/app/." "$dest/"
chmod +x "$dest/MozaG29Bridge"
cp "$here/uninstall.sh" "$dest/uninstall.sh"
chmod +x "$dest/uninstall.sh"
cp "$here/moza-g29-bridge.png" "$data/icons/hicolor/256x256/apps/moza-g29-bridge.png"
cp "$here/moza-g29-bridge.svg" "$data/icons/hicolor/scalable/apps/moza-g29-bridge.svg"

# Desktop entries quote Exec arguments; inside quotes \ " ` $ are escaped, and \ doubles again.
exec_path=$(printf '%s' "$dest/MozaG29Bridge" | sed -e 's/[\\"`$]/\\\\&/g')
sed -e "s|@EXEC@|\"$exec_path\"|" -e "s|@TRYEXEC@|$dest/MozaG29Bridge|" \
    "$here/moza-g29-bridge.desktop.in" > "$data/applications/moza-g29-bridge.desktop"
chmod 644 "$data/applications/moza-g29-bridge.desktop"

command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$data/applications" >/dev/null 2>&1 || true
command -v gtk-update-icon-cache >/dev/null 2>&1 && gtk-update-icon-cache -q -t "$data/icons/hicolor" >/dev/null 2>&1 || true

echo "Done. Open \"MOZA G29 Bridge\" from your app menu."
echo "To remove it later, run: $dest/uninstall.sh"
