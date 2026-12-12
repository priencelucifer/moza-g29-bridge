#!/bin/sh
# Builds Linux packages from what build-release.sh staged:
#   dist/moza-g29-bridge_<version>_amd64.deb      Ubuntu, Linux Mint, Debian
#   dist/moza-g29-bridge-<version>-1.x86_64.rpm   Fedora and other rpm-based systems
# Run on Linux after build-release.sh. Needs dpkg-deb and rpmbuild (Ubuntu: sudo apt install rpm).
#
# Both install the app to /opt/moza-g29-bridge with a menu entry, plus the two system files the
# app's "Set it up" step would otherwise write (udev rule, vhci-hcd at boot), so it's ready to use.
# No AppImage: Start re-runs the app through pkexec, and root can't read an AppImage's FUSE mount.
set -eu
repo=$(cd "$(dirname "$0")/../.." && pwd)
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$repo/App/MozaG29Bridge.App.csproj" | head -n 1)
stage=$repo/dist/stage/moza-g29-bridge-$version-linux-x64
url=$(cat "$repo/packaging/repo-url.txt")
summary="Use a MOZA wheel as a Logitech G29 in GeForce NOW"
[ -x "$stage/app/MozaG29Bridge" ] || { echo "Run packaging/linux/build-release.sh first." >&2; exit 1; }

# 1. The installed files, shared by both packages
root=$repo/dist/pkgroot
rm -rf "$root"
app=$root/opt/moza-g29-bridge
icons=$root/usr/share/icons/hicolor
doc=$root/usr/share/doc/moza-g29-bridge
mkdir -p "$app" "$root/usr/bin" "$root/usr/share/applications" "$icons/256x256/apps" "$icons/scalable/apps" \
         "$doc" "$root/etc/udev/rules.d" "$root/etc/modules-load.d"
cp -R "$stage/app/." "$app/"
chmod 755 "$app/MozaG29Bridge"
ln -s /opt/moza-g29-bridge/MozaG29Bridge "$root/usr/bin/moza-g29-bridge"
sed -e 's|@EXEC@|/opt/moza-g29-bridge/MozaG29Bridge|' -e 's|@TRYEXEC@|/opt/moza-g29-bridge/MozaG29Bridge|' \
    "$repo/packaging/linux/moza-g29-bridge.desktop.in" > "$root/usr/share/applications/moza-g29-bridge.desktop"
cp "$stage/moza-g29-bridge.png" "$icons/256x256/apps/moza-g29-bridge.png"
cp "$stage/moza-g29-bridge.svg" "$icons/scalable/apps/moza-g29-bridge.svg"
cp "$repo/LICENSE" "$repo/THIRD-PARTY-NOTICES.md" "$doc/"
cp -R "$stage/licenses" "$doc/licenses"
cp "$repo/Linux/udev/70-moza-g29-bridge.rules" "$root/etc/udev/rules.d/"
printf 'vhci-hcd\n' > "$root/etc/modules-load.d/vhci-hcd.conf"
chmod -R u+rwX,go+rX,go-w "$root"

# Run after install and after removal: load the rule and the USB/IP driver now, so no restart is needed.
# Failures are fine (containers, or Ubuntu without linux-modules-extra); the app's checks explain those.
after_install='udevadm control --reload-rules >/dev/null 2>&1 || true
udevadm trigger --subsystem-match=input --subsystem-match=hidraw >/dev/null 2>&1 || true
modprobe vhci-hcd >/dev/null 2>&1 || true'
after_remove='udevadm control --reload-rules >/dev/null 2>&1 || true'

# 2. .deb
deb=$repo/dist/moza-g29-bridge_${version}_amd64.deb
mkdir -p "$root/DEBIAN"
cat > "$root/DEBIAN/control" <<EOF
Package: moza-g29-bridge
Version: $version
Architecture: amd64
Maintainer: priencelucifer <53088327+priencelucifer@users.noreply.github.com>
Installed-Size: $(du -sk --exclude=DEBIAN "$root" | cut -f1)
Depends: libc6, libstdc++6, libfontconfig1, libx11-6, libice6, libsm6, libicu78 | libicu76 | libicu74 | libicu72 | libicu70, pkexec | policykit-1
Section: games
Priority: optional
Homepage: $url
Description: $summary
 Makes a MOZA wheel base show up as a Logitech G29, which GeForce NOW
 supports, and sends the game's force feedback back to the wheel.
EOF
printf '/etc/udev/rules.d/70-moza-g29-bridge.rules\n/etc/modules-load.d/vhci-hcd.conf\n' > "$root/DEBIAN/conffiles"
printf '#!/bin/sh\n%s\nexit 0\n' "$after_install" > "$root/DEBIAN/postinst"
printf '#!/bin/sh\n%s\nexit 0\n' "$after_remove" > "$root/DEBIAN/postrm"
chmod 755 "$root/DEBIAN/postinst" "$root/DEBIAN/postrm"
dpkg-deb --root-owner-group -Zxz --build "$root" "$deb" >/dev/null
rm -rf "$root/DEBIAN"
echo "Built ${deb#$repo/}"

# 3. .rpm (packs the same files; AutoReqProv off because the app carries its own .NET)
top=$repo/dist/rpmbuild
rm -rf "$top"
mkdir -p "$top/SPECS"
cat > "$top/SPECS/moza-g29-bridge.spec" <<EOF
Name: moza-g29-bridge
Version: $version
Release: 1
Summary: $summary
License: MIT
URL: $url
BuildArch: x86_64
AutoReqProv: no
Requires: polkit, libicu, fontconfig, libX11, libICE, libSM
%global debug_package %{nil}
%global __os_install_post %{nil}
%define _build_id_links none

%description
Makes a MOZA wheel base show up as a Logitech G29, which GeForce NOW supports,
and sends the game's force feedback back to the wheel.

%install
cp -a "$root/." "%{buildroot}/"

%post
$after_install

%postun
$after_remove

%files
/opt/moza-g29-bridge
/usr/bin/moza-g29-bridge
/usr/share/applications/moza-g29-bridge.desktop
/usr/share/icons/hicolor/256x256/apps/moza-g29-bridge.png
/usr/share/icons/hicolor/scalable/apps/moza-g29-bridge.svg
/usr/share/doc/moza-g29-bridge
%config(noreplace) /etc/udev/rules.d/70-moza-g29-bridge.rules
%config(noreplace) /etc/modules-load.d/vhci-hcd.conf
EOF
rpmbuild -bb --quiet --define "_topdir $top" "$top/SPECS/moza-g29-bridge.spec"
cp "$top"/RPMS/x86_64/moza-g29-bridge-"$version"-1.x86_64.rpm "$repo/dist/"
echo "Built dist/moza-g29-bridge-$version-1.x86_64.rpm"
