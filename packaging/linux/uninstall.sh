#!/bin/sh
# Removes MOZA G29 Bridge that install.sh put in your home folder.
# Your settings stay in ~/.config/moza-g29-bridge, and the system files that setup added stay too;
# the README says how to remove those.
set -eu
data=${XDG_DATA_HOME:-$HOME/.local/share}
rm -f "$data/applications/moza-g29-bridge.desktop" \
      "$data/icons/hicolor/256x256/apps/moza-g29-bridge.png" \
      "$data/icons/hicolor/scalable/apps/moza-g29-bridge.svg"
rm -rf "$data/moza-g29-bridge"
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$data/applications" >/dev/null 2>&1 || true
echo "MOZA G29 Bridge is removed."
