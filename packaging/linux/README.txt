MOZA G29 Bridge for Linux
=========================

Makes your MOZA wheel look like a Logitech G29, so GeForce NOW (in Chrome)
accepts it with force feedback. Not made by or connected with MOZA,
Logitech or NVIDIA.

Full guide, troubleshooting and updates:
  @REPO_URL@

Install (once)
  1. Open a terminal in this folder (right-click in the folder, "Open in Terminal").
  2. Type:  ./install.sh   and press Enter. It doesn't need your password.
  3. Open "MOZA G29 Bridge" from your app menu.

First start
  The app checks your PC. Press "Set it up" when it asks: Linux shows its own
  password prompt, once, to add a small permission rule for the wheel and
  the virtual USB driver. Then plug in the wheel and follow the steps.

Every time
  Open the app, press Start (it asks for your password again, because it
  adds a USB device), then open GeForce NOW. Press Stop when you're done.

Try it without installing
  ./app/MozaG29Bridge          (or with --demo for a pretend wheel)

Remove
  ~/.local/share/moza-g29-bridge/uninstall.sh
  Settings stay in ~/.config/moza-g29-bridge. Setup also added two system
  files; remove them with:
  sudo rm /etc/udev/rules.d/70-moza-g29-bridge.rules /etc/modules-load.d/vhci-hcd.conf

Third-party licenses are in the "licenses" folder.
