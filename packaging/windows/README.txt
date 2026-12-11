MOZA G29 Bridge for Windows
===========================

Makes your MOZA wheel look like a Logitech G29, so GeForce NOW accepts it,
with force feedback. Not made by or connected with MOZA, Logitech or NVIDIA.

Full guide, troubleshooting and updates:
  @REPO_URL@

Before you start
  - Windows 11, 64-bit.
  - MOZA Pit House installed and running, with the wheel set to 900 degrees.
  - Smart App Control must be off (Windows Security > App & browser control).
    It blocks this app because the app isn't signed.

Start
  1. Keep this whole folder together. Move it somewhere permanent first,
     such as C:\MozaG29Bridge (not inside the zip, and not Downloads).
  2. Double-click MozaG29Bridge.exe (the wheel icon).
     If Windows says "Windows protected your PC", click "More info",
     then "Run anyway".
  3. Click Yes when Windows asks whether the app can make changes.
     It needs Administrator rights to create the virtual wheel.
  4. Follow the setup. Press "Download it" when it asks for the G29 profile.
  5. Press Start. The first time, Windows may ask to install the virtual
     wheel drivers: allow it. Then open GeForce NOW.

Every time
  Open MOZA Pit House, open this app, press Start, then open GeForce NOW.
  Press Stop when you're done.

Remove
  In the app: Settings > "Remove leftover virtual wheel". Then delete this
  folder. Your settings are in %APPDATA%\moza-g29-bridge.

Third-party licenses are in the "licenses" folder.
