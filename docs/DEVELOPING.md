# For developers

Notes on how the bridge works, how to build it and how to use the command-line tool. If you
just want to use the app, the [README](../README.md) has everything you need.

## How it works

The bridge reads the MOZA wheel base and shows the system a virtual Logitech G29
(046D:C24F, bcdDevice 0x8900), which GeForce NOW accepts. Force-feedback commands that
GeForce NOW sends to the G29 are decoded and played on the MOZA. The approach comes from
[hicwic/g25-w11-driver](https://github.com/hicwic/g25-w11-driver), which does the same for a
Logitech G25; no code is copied from it.

```
MOZA R3 --DirectInput--> bridge --HIDMaestro--> virtual G29 (046D:C24F) --> GeForce NOW
   ^                                                  |
   +--- DirectInput effects <-- LogitechFfb.Parse <---+  (G29 force-feedback reports)
```

On Linux, the virtual G29 is a USB device the bridge serves itself through the kernel's
USB/IP driver (`vhci_hcd`), and the MOZA is read through evdev.

The desktop app (`App/`, Avalonia) is a front end: it runs the same program as a child
process (`MozaG29Bridge --engine <command> --ipc`) and reads its JSON-lines output. The
command-line tool keeps working on its own.

## Building the downloads

Both scripts need the .NET 10 SDK and write to `dist/`. Both run on Linux (the Windows
build is cross-compiled there, and still gets its Administrator manifest and icon).

```bash
./packaging/windows/build-release.sh   # dist/moza-g29-bridge-<version>-windows-x64.zip (also needs zip)
./packaging/linux/build-release.sh     # dist/moza-g29-bridge-<version>-linux-x64.tar.gz
./packaging/linux/build-packages.sh    # .deb and .rpm from the Linux build (needs dpkg-deb and rpmbuild)
```

The packages install to `/opt/moza-g29-bridge` and include the udev rule and the vhci-hcd
boot setting, so Linux setup needs no password step. The **Linux packages** workflow
(`.github/workflows/linux-packages.yml`, run from the Actions tab) builds them, installs and
removes each on clean Ubuntu, Debian and Fedora, and attaches them to a release if you give
it a tag.

The version comes from `<Version>` in `App/MozaG29Bridge.App.csproj`. Both scripts leave
out the G29 profile and debug symbols, and add a `licenses` folder
(`packaging/collect-licenses.sh`). The repo address printed in each download's `README.txt`
comes from `packaging/repo-url.txt`.

On Windows you can also publish the app folder directly:

```powershell
dotnet publish App -c Release -r win-x64 --self-contained -o dist\win
```

Publish as a folder, not a single file: HIDMaestro uses `Assembly.Location`, which is empty
in a single-file exe.

The Linux download is a folder plus an installer, not an AppImage, on purpose. An AppImage
runs from a private mount that only your user can read, so the password step, which runs
the app's own program as root, couldn't reach it.

`MozaG29Bridge --demo` shows the app with a pretend wheel, without touching any device.
The app's own checks (setup with a pretend wheel, settings, the link to the bridge, and
screenshots of each screen):

```bash
dotnet run --project tools/AppCheck -c Release -- /tmp/shots
```

They should end with `ALL APP CHECKS PASSED`.

## Files

| File | What it does |
| --- | --- |
| `Program.cs` | `selftest`, `simulate`, `probe`, `test`, `bridge`, `cleanup` (and `setup` on Linux); options and input mapping shared by both systems |
| `LogitechFfb.cs` | Decodes the Logitech force-feedback commands GeForce NOW sends (constant force, damper, spring, stop, autocentre) |
| `FfbSlots.cs` | Maps the G29's 4 effect slots and autocentre onto wheel effects; creates each effect once, then updates it in place |
| `WheelState.cs` | The wheel and G29 states both systems use |
| `WheelTest.cs` | The wheel test: shows steering and pedals, plays test effects and checks whether the wheel moved the right way |
| `Ipc.cs` | The messages the app reads from the bridge when it runs it (`--ipc`) |
| `Windows/` | `MozaWheel.cs` (the R3 through DirectInput) and `WindowsCommands.cs` (HIDMaestro virtual G29, Administrator checks) |
| `Linux/` | `VirtualG29.cs` (the virtual G29 as a USB/IP device), `EvdevWheel.cs` (the R3 through evdev), `LinuxCommands.cs`, the udev rule |
| `SelfTest.cs` | Decoder checks built from a real GeForce NOW capture |
| `Simulation.cs` | Fake-wheel scenarios, input mapping, options, profile load, trace replay |
| `App/` | The desktop app (Avalonia, Windows and Linux) |
| `tools/AppCheck/` | The app's checks and screenshots |
| `packaging/` | The downloads: `windows/build-release.sh`, `linux/build-release.sh` (with `install.sh`, `uninstall.sh`, the app menu entry and icon) and `collect-licenses.sh` |

## Setup for building from source (once)

1. Install the .NET 10 SDK:
   ```powershell
   winget install Microsoft.DotNet.SDK.10
   ```
2. HIDMaestro 1.7.3 is already in `lib\` (MIT, see `lib\LICENSE-HIDMaestro.txt`). The .NET SDK adds the
   Windows SDK projection it needs (Microsoft.Windows.SDK.NET, WinRT.Runtime) by itself.
   The G29 profile is **not** in this repo: it comes from a folder of the g25
   project marked "all rights reserved" for now. Fetch it yourself, together
   with the GeForce NOW traces used by `simulate`:
   ```powershell
   git clone https://github.com/hicwic/g25-w11-driver $env:TEMP\g25-w11-driver
   ```
   ```powershell
   Copy-Item $env:TEMP\g25-w11-driver\virtual-g29\profiles\logitech-g29-usbip.json profiles\; New-Item -ItemType Directory -Force traces; Copy-Item $env:TEMP\g25-w11-driver\tools\ghub-uninstall\bridge-trace*working.txt traces\
   ```
3. Build from a folder with a **short path**, such as `C:\src\moza-g29-bridge`.
   Deep folders push .NET's build files past Windows' 260-character path limit,
   and the build fails with "Could not copy the file ... because it was not found".
   ```powershell
   dotnet build -c Release
   ```
   The exe ends up in `bin\Release\net10.0-windows10.0.26100.0\win-x64\`.
   If **Smart App Control** is on (Windows Security → App & browser control),
   Windows blocks the exe because it's unsigned. See "Things to know" in the README.
4. In Pit House, set the R3 rotation to **900°**, which matches the virtual G29.
   Close Logitech G HUB if you have it.

## Run

```powershell
.\moza-g29-bridge.exe simulate C:\src\moza-g29-bridge\traces\bridge-trace-working.txt C:\src\moza-g29-bridge\traces\bridge-trace-no-ghub-working.txt
```

Then find your pedal axes. Press each pedal fully and note which axis moves
and whether it reads 0 or 65535 at rest:

```powershell
.\moza-g29-bridge.exe probe
```

Start the bridge from an **Administrator** terminal. Add `--install-driver`
the first time only. Adjust the axes to match what `probe` showed:

```powershell
.\moza-g29-bridge.exe bridge --install-driver --throttle Y --brake Z --clutch RZ
```

Leave it running and start GeForce NOW. Press Ctrl+C to stop; that releases
the wheel and removes the virtual G29.

## Linux

The bridge creates a real-looking USB G29 through the kernel's own USB/IP
driver, so Linux's Logitech wheel driver (`hid-logitech`, with force
feedback) takes it, and games see an ordinary G29.

**Tested so far:** `selftest` and `simulate` pass on Linux. In a virtual
machine running Ubuntu's 6.17 kernel, the Logitech driver bound to the
virtual G29, a force effect sent to it came back to the bridge, and the whole
bridge ran end to end with a stand-in MOZA wheel (steering, pedals, buttons,
clean removal on exit). **Not tested:** a real R3, its force feedback on
Linux, and GeForce NOW on Linux.

Setup, once:

1. Install the .NET 10 SDK (on Ubuntu: `sudo apt install dotnet-sdk-10.0`).
2. Load the USB/IP driver. On Ubuntu it's in `linux-modules-extra`:
   ```bash
   sudo modprobe vhci-hcd
   ```
   To load it at every boot: `echo vhci-hcd | sudo tee /etc/modules-load.d/vhci-hcd.conf`
3. Install the udev rule, so `probe` can read the wheel without `sudo`:
   ```bash
   sudo cp Linux/udev/70-moza-g29-bridge.rules /etc/udev/rules.d/ && sudo udevadm control --reload && sudo udevadm trigger
   ```
   Unplug and replug the R3 afterwards. `sudo ./moza-g29-bridge setup` does
   steps 2 and 3 for you (it also loads the driver at every boot).
4. Fetch the G29 profile and the traces as in Setup step 2 (with `git clone`
   and `cp` into `profiles/` and `traces/`). The bridge also works without
   the profile, using the G29 layout built into it.
5. Build: `dotnet build -c Release`. The program ends up in
   `bin/Release/net10.0/`.
6. For force feedback from the R3, Linux needs kernel **6.15 or newer**, which
   added MOZA bases to its `hid-universal-pidff` driver. Older kernels still
   give you steering and pedals, with no force feedback. Check with `uname -r`.

Run, from `bin/Release/net10.0/`:

```bash
./moza-g29-bridge selftest
./moza-g29-bridge simulate ../../../traces/bridge-trace-working.txt ../../../traces/bridge-trace-no-ghub-working.txt
sudo ./moza-g29-bridge devicetest
./moza-g29-bridge probe
sudo ./moza-g29-bridge bridge --throttle Y --brake Z --clutch RZ
```

- `devicetest` needs no wheel. It creates the virtual G29 for a few seconds
  and checks that Linux treats it as a G29 with force feedback. It should end
  with `VIRTUAL G29 WORKS`.
- `probe` shows which axes your pedals use. Linux names them `X`, `Y`, `Z`,
  `RX`, `RY`, `RZ`, `S0`, `S1`, `WHEEL`, `GAS` and `BRAKE`.
- `bridge` needs `sudo` to attach the virtual USB device. It takes the R3 for
  itself while it runs, so games see only the G29; `--no-grab` turns that off.
  Ctrl+C removes the virtual G29. If a run crashed, `sudo ./moza-g29-bridge cleanup`
  removes what it left behind.
- Set the R3 to 900° of rotation first, in Pit House on Windows or a Linux
  tool such as Boxflat.

Still unknown on Linux:

- Whether GeForce NOW's Linux app accepts wheels at all, and this one in
  particular. NVIDIA's announcement of the Linux app doesn't mention wheels.
- Which way the R3 pushes. If it pushes into turns, add `--invert-ffb`.
- Whether your distribution's kernel has `vhci-hcd` and, for force feedback,
  MOZA support in `hid-universal-pidff`.

## Command-line options

- **The wheel pushes into turns instead of resisting:** add `--invert-ffb`.
- **A pedal reads "pressed" at rest:** add `--invert-throttle`, `--invert-brake` or `--invert-clutch`.
- **No clutch pedal:** `--clutch none` keeps the G29's clutch released.
- **The console shows `Unhandled force-feedback report ...`:** a game sent an
  effect type the decoder doesn't know. Run with `--trace-output` and keep the log.
- **GeForce NOW ignores the wheel:** run `cleanup` as Administrator, then
  start the bridge again. A leftover virtual G29 from a crashed run blocks the new one.

## Things the design depends on

These look odd in the code but are on purpose.

- **GFN keeps an allowlist of wheel VID/PIDs.** NVIDIA downloads it (`RIDevices.json`), and
  GFN identifies a device by **VID:PID:bcdDevice**.
- **The virtual G29 must use HIDMaestro's USB/IP backend.** That is the profile
  `logitech-g29-usbip`, which reports bcdDevice **0x8900**. GFN rejects the UMDF backend
  (bcdDevice 0x0100).
- **A stale 046D:C24F device left over from a crashed run makes GFN ignore the new one.**
  That's why `bridge` and `cleanup` remove every 046D:C24F device first.
- **Logitech G HUB isn't needed.** The g25 author's trace `bridge-trace-no-ghub-working.txt`
  shows GFN working without it.
- **GFN sends classic Logitech (lg4ff) force-feedback reports of 7 bytes.**
  - The first byte is `(slot mask << 4) | op`. The ops are:
    `0` download, `1` download+play, `C` refresh, `2` play, `3` stop,
    `4` autocentre on, `5` autocentre off.
  - `F8 ..` is an extended command. Of those, only `FE 0D` (autocentre strength) matters.
  - Effect types: `00` constant, `08` variable (GFN sends `11 08 LL 80`), `0C` hi-res
    damper, `0B` hi-res spring.
  - The Linux `hid-lg4ff` driver was the reference for this format.
- **Pedals: the virtual G29 expects 1.0 = released and 0.0 = fully pressed.** This is the
  Logitech convention. The g25 docs say "255 released, 0 pressed" and that's passed through
  as-is.
- **HIDMaestro quirk:** the USB/IP backend puts byte 0 of an output report in
  `packet.ReportId`, even though the G29 has no report IDs. `Program.Bridge` adds it back in
  front of the data.
- **DirectInput force feedback needs Exclusive cooperative level and a window handle.** The
  code uses a hidden WinForms `Form` for that.

### On Linux

- **The virtual G29 is a USB/IP device served in-process** (`Linux/VirtualG29.cs`). The bridge writes
  `port sockfd devid speed` to `/sys/devices/platform/vhci_hcd.0/attach`, using one end of a TCP loopback
  socket pair, and answers USB/IP commands on the other end. The kernel then sees a real USB G29 and
  `hid-logitech`/`hid-lg4ff` binds to it, so games get evdev force feedback and a hidraw node.
- **UHID doesn't work for this:** `hid-lg` refuses devices that aren't USB (`hid_is_usb`).
- **Unchanged input reports are repeated every 100 ms** (`VirtualG29.RepeatInterval`). Without that, the
  first report can be dropped while the Logitech driver starts, and games read every axis as 0 until the
  wheel moves: wheel full left and all pedals fully pressed. A test in a virtual machine caught this.
- **The R3 is read through evdev** (`Linux/EvdevWheel.cs`) and grabbed by default (`--no-grab`). Its force
  feedback goes through `EVIOCSFF`, which needs `hid-universal-pidff` with MOZA support (kernel 6.15+).
- `bridge`, `devicetest` and `cleanup` need root for the vhci attach/detach. `probe` needs only the udev rule.

## The desktop app in detail

The command-line tool is still the core; the app is a front end that runs it.

- **Toolkit: Avalonia 12** (MIT). One C# codebase for Windows and Linux that reuses the bridge's own
  classes. WPF/WinForms are Windows-only and MAUI has no Linux desktop.
- **One exe holds both.** `MozaG29Bridge(.exe) --engine <command> --ipc ...` runs `Program.Run` (the CLI)
  inside the app's exe; the app starts itself that way as a child process for `probe`, `bridge`,
  `cleanup` and (Linux) `setup`. This keeps device code out of the UI process, and on Linux lets only
  the child run as root.
- **IPC** (`Ipc.cs`): with `--ipc`, the CLI prints JSON lines `{"t":"<type>",...}` on stdout (`wheel`,
  `nowheel`, `axes`, `running`, `status`); other lines are log text, and `Error: ...` lines become the
  app's error. The child stops cleanly when its stdin gets `stop` or closes. That works through
  `pkexec`, where the app can't signal a root process.
- **Admin:** Windows: `App/app.manifest` is `requireAdministrator`, so UAC asks once at launch and the
  child inherits it. Linux: the app runs as the user; probe runs as the user (udev rule); bridge,
  cleanup and setup go through `pkexec`.
- **Setup wizard:** `AxisDetector` takes the first sample as rest, then picks the axis that moves most
  (steering 0.2 of full range, pedals 0.6) and flags a pedal as inverted if it rested above 32767.
- **Settings** are JSON in the user's app-data folder (`moza-g29-bridge/settings.json`); `AppSettings.BridgeArgs()`
  turns them into CLI options. `--install-driver` is passed until the first successful start.
- **Profile:** on Windows, if `profiles/logitech-g29-usbip.json` is missing next to the exe, the check
  screen offers to download it from hicwic/g25-w11-driver onto the user's own PC (checked by its `id`).
  It's still never committed or bundled in the repo.
- **Test screen:** runs `--engine test --ipc` (no Administrator or root: no virtual G29). The app sends
  `play <left|right|centre|bumps|heavy|spring|none>` and `set <ffb-gain|invert-ffb|invert-throttle|invert-brake|invert-clutch> <value>`
  lines on stdin; `bridge` also accepts the `set` lines, so Strength and Reverse force apply live.
  Effects are built as Logitech reports, where a constant force level above 0x80 pushes left (from
  Linux hid-lg4ff); that convention is what "Pull left" checks on a real wheel. `--ffb-gain` scales
  every force. `simulate` covers the test with a fake wheel.
- `--demo` runs the UI against `DemoEngine` (a pretend wheel) and touches no device.
- `tools/AppCheck` runs the logic checks, the real engine (`selftest`, `probe` with no wheel) and the
  whole wizard against the demo wheel, then saves headless screenshots of every screen. It needs no
  display. Screenshots for the README are in `docs/screenshots/`.
- **Linux release:** `packaging/linux/build-release.sh` publishes self-contained linux-x64 into
  `dist/` and tars it with `install.sh` (per-user, no sudo: `~/.local/share/moza-g29-bridge`, a
  `.desktop` entry with `StartupWMClass=MozaG29Bridge`, hicolor icons) and `uninstall.sh`. Not an
  AppImage: its FUSE mount is readable only by the user, so `pkexec` (root) couldn't run the app's own
  exe for `setup`/`bridge`. Tested in a container: install as a fresh user, launch, `pkexec setup` with
  a test-only polkit rule (writes both /etc files); vhci-hcd can't load there.
- Icon: `App/Assets/icon.png` (window, Linux), `icon.ico` (Windows exe), `packaging/linux/moza-g29-bridge.svg`.
- **Windows publish as a folder, not single-file:** HIDMaestro.Core uses `Assembly.Location`, which
  is empty in a single-file exe.
- Tested on my own PC (Dec 2026): the Windows app with a MOZA R3; the virtual G29 shows up with
  version 8900. Not tested yet: GeForce NOW in a real game, `pkexec` on a real desktop, Linux with a
  real wheel, and whether "Pull left" really pulls left on an R3 (the test screen is there to find out).

## Known shortcuts (search the code for `shortcut:`)

- `PurgeStaleVirtualG29` removes **every** 046D:C24F device, a real Logitech G29 included.
- The `FE 0D` autocentre strength is read as linear 0..255.
- The variable-force ramp (L1→L2) is ignored; only L1 is used.
- The damper's clip byte is ignored.

## Contributing

- **Never commit** `profiles/*.json` or `traces/` (they're in `.gitignore`). The profile comes from a
  folder of the g25 project marked "all rights reserved", and the traces are GPL and contain another
  user's Windows paths.
- Keep `LogitechFfb.cs` and `SelfTest.cs` compilable as C# 5.
- Run `selftest`, `simulate` and the AppCheck checks after changing the decoder, the slots, the input
  mapping or the app.
- Update `THIRD-PARTY-NOTICES.md` when a dependency changes.
