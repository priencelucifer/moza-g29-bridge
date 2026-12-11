# MOZA G29 Bridge

**Play GeForce NOW with your MOZA wheel.** GeForce NOW doesn't support MOZA wheel bases, but it
does support the Logitech G29. This free app makes your MOZA wheel show up as a G29, and sends
the game's force feedback back to your wheel.

I wrote it because I have a MOZA R3 and wanted to use it on GeForce NOW.

![The app while the bridge runs](docs/screenshots/6-home-running.png)

> **Early test version.** On my R3 with Windows 11, the app finds the wheel and Windows sees the
> virtual G29. I haven't played a real GeForce NOW game with it yet, so please read
> [Not tested yet](#not-tested-yet) before you rely on it.

- [Does it work with my wheel?](#does-it-work-with-my-wheel)
- [What you need](#what-you-need)
- [Download](#download)
- [Install and use on Windows](#install-and-use-on-windows)
- [Install and use on Linux](#install-and-use-on-linux)
- [Playing on GeForce NOW](#playing-on-geforce-now)
- [Test your wheel and pedals](#test-your-wheel-and-pedals)
- [Troubleshooting](#troubleshooting)
- [Not tested yet](#not-tested-yet)
- [Things to know](#things-to-know)
- [Uninstall](#uninstall)
- [Disclaimer](#disclaimer)
- [Credits and license](#credits-and-license)

## Does it work with my wheel?

| Wheel base | Status |
| --- | --- |
| MOZA R3 | Works on Windows. Not tried on a real Linux PC yet. |
| Other MOZA bases (R5, R9, R12, R16, R21 and others) | Should work, since the app looks for any MOZA wheel base, but I haven't been able to try one. |

The app reads the wheel base and the pedals plugged into it. Pedals connected to the PC with
their own USB cable aren't supported yet.

If you try another MOZA base, please [open an issue](../../issues) and let me know whether it worked.

## What you need

**On Windows**

- Windows 11, 64-bit. Windows 10 might work, but hasn't been tried.
- MOZA Pit House, installed and **running** while you play. In Pit House, set the wheel's
  rotation to **900°**, which matches a G29.
- **Smart App Control turned off** (Windows Security > App & browser control > Smart App
  Control). It blocks this app, because the app isn't signed. Turning it off is your call: it
  protects against unknown programs. Recent Windows 11 updates let you turn it back on from the
  same page, but the app is blocked again while it's on.
- The GeForce NOW app, or GeForce NOW in your browser.

You don't need Logitech G HUB.

**On Linux**

- A 64-bit Intel or AMD PC with a desktop such as Ubuntu, Fedora or Mint.
- Linux kernel **6.15 or newer** for force feedback (check with `uname -r`). Older kernels still
  give you steering and pedals, without force feedback.
- Set the wheel to 900° of rotation first, in Pit House on Windows or with a Linux tool such as
  Boxflat.

You don't need to install .NET or anything else: the downloads have everything inside.

## Download

Get the newest version from the **[Releases page](../../releases)**:

- **Windows:** `moza-g29-bridge-<version>-windows-x64.zip`
- **Linux:** `moza-g29-bridge-<version>-linux-x64.tar.gz`

Each release also lists SHA-256 checksums if you want to check your download.

## Install and use on Windows

**First time**

1. **Unzip the download** to a folder you'll keep, such as `C:\MozaG29Bridge`. Right-click the
   zip, choose **Extract All**, and pick that folder. Don't run the app from inside the zip.
2. **Open MOZA Pit House** and plug in your wheel.
3. **Double-click `MozaG29Bridge.exe`** in the folder (it has the wheel icon).
   - If Windows says **"Windows protected your PC"**, click **More info**, then **Run anyway**.
     This shows up because the app isn't signed.
   - Click **Yes** when Windows asks whether the app can make changes. The app needs
     Administrator rights to create the virtual wheel.
4. **Follow the setup.** The app checks your PC first.
   - If it asks for the **G29 profile**, press **Download it**. This is one small file from the
     [g25-w11-driver](https://github.com/hicwic/g25-w11-driver) project, which the app can't
     include itself.
   - Turn the wheel and press each pedal when it asks. It finds the right axes by itself, and
     tells you if a pedal reads backwards. No clutch? Press **I have no clutch**.

   ![Setup checks your PC](docs/screenshots/1-setup-check-computer.png)
5. **Press Start.** The first time, the app installs the virtual wheel drivers, and Windows may
   ask you to allow them. Allow them.

**Every time after that**

1. Open MOZA Pit House.
2. Open MOZA G29 Bridge and press **Start**.
3. Open GeForce NOW and play.
4. Press **Stop** when you're done, or just close the app. Either one removes the virtual wheel.

![Home screen, ready to start](docs/screenshots/5-home-ready.png)

## Install and use on Linux

**Install (once)**

1. Unpack the download: right-click it and choose **Extract Here**.
2. Open a terminal in the unpacked folder (right-click inside the folder, **Open in Terminal**)
   and run:

   ```bash
   ./install.sh
   ```

   It doesn't ask for your password. It puts the app in `~/.local/share/moza-g29-bridge` and adds
   **MOZA G29 Bridge** to your app menu.
3. Open **MOZA G29 Bridge** from the app menu. On the first screen, press **Set it up**. Linux
   asks for your password once, to add a permission rule for the wheel and turn on its virtual
   USB driver.
4. Unplug the wheel, plug it back in, and follow the rest of the setup (turn the wheel, press
   each pedal).

![Setup on Linux](docs/screenshots/9-linux-setup.png)

**Every time:** open the app and press **Start**. It asks for your password again, because it
adds a USB device. Then open GeForce NOW. Press **Stop** when you're done.

The app needs `pkexec` (polkit) for the password prompt. Desktop Ubuntu, Fedora and Mint already
have it, and the app's first screen tells you if it's missing.

## Playing on GeForce NOW

1. Press **Start** in the app before you open GeForce NOW.
2. In the game's controller settings, pick the **Logitech G29** if it asks which wheel you have.
3. If the wheel pulls into turns instead of resisting them, turn on **Reverse the force** in the
   app's Settings. It changes right away.

The Logitech G29 is on GeForce NOW's list of supported wheels. Each game still decides whether
it supports wheels at all.

## Test your wheel and pedals

Press **Test wheel and pedals** on the home screen before you play. It shows your steering and
each pedal, and plays short force-feedback tests: pull left, pull right, back to centre, road
bumps, heavy steering and a centre spring. After each test it tells you whether the wheel did
the right thing. **Strength**, **Reverse force** and **Backwards** pedals change right away and
are saved for next time. Games don't see the wheel while the test screen is open.

![Test screen](docs/screenshots/8-test.png)

## Troubleshooting

| Problem | What to do |
| --- | --- |
| Windows blocks the app and there's no **Run anyway** | Smart App Control is on. Turn it off (see [What you need](#what-you-need)), or don't use the app. |
| "The app needs Administrator rights" | Close the app, open it again and click **Yes** when Windows asks. |
| "Your MOZA wheel wasn't found" | Plug the wheel in and switch it on, check that Pit House sees it, wait a few seconds and press **Start** again. |
| "The G29 profile file is missing" | Open Settings > **Run setup again** and press **Download it**. Your PC needs internet for this. |
| GeForce NOW doesn't see the wheel | In the app, open Settings > **Remove leftover virtual wheel**, then press **Start** again. A virtual wheel left over from a crash can block the new one. Start the app before GeForce NOW. |
| The virtual wheel drivers won't install | Check whether **Memory integrity** is on (Windows Security > Device security > Core isolation). I don't know yet whether the drivers load with it on. |
| The wheel pulls the wrong way | Settings > **Reverse the force**. |
| A pedal shows "pressed" when you're not touching it | Tick **Backwards** for that pedal on the test screen, or run setup again. |
| No force feedback on Linux | Check `uname -r`: you need kernel 6.15 or newer. |
| Linux setup says the virtual USB driver couldn't be loaded | On Ubuntu it's in an extra package. Run `sudo apt install linux-modules-extra-$(uname -r)`, restart, and press **Set it up** again. |
| Linux says the app isn't allowed to read the wheel | Press **Set it up**, then unplug the wheel and plug it back in. |

Still stuck? [Open an issue](../../issues) and paste in the details the app shows with the
error.

## Not tested yet

This is an early version. So far I've only used it with my own MOZA R3 on Windows 11. Things I
haven't tested yet:

- **Playing a real game on GeForce NOW**, including how force feedback feels in a game.
- **Other MOZA wheel bases** than the R3.
- **Anything on a real Linux PC:** the virtual wheel, the password prompt, the R3's force
  feedback, and whether GeForce NOW on Linux accepts wheels at all. The Linux side has only run
  in a virtual machine with a stand-in wheel so far.
- **Windows 10.**
- **Memory integrity on:** whether the virtual wheel drivers load with it.
- **With or without Logitech G HUB.** GeForce NOW's own page recommends G HUB for Logitech
  wheels. The project this is based on found GeForce NOW working without it, so this app doesn't
  need it, but I haven't compared the two.
- **Closing Pit House while the bridge runs.** Keep Pit House open.

If you try any of these, an issue saying what happened would help a lot.

## Things to know

- **Drivers.** On Windows, the app installs two drivers the first time you press Start: a
  virtual HID driver from [HIDMaestro](https://github.com/hifihedgehog/HIDMaestro), signed with
  its own certificate that it adds as trusted, and the
  [usbip-win2](https://github.com/vadimgrn/usbip-win2) virtual USB driver, which is signed by
  Microsoft. Only install them if you're comfortable with that.
- **A real Logitech G29 gets removed too.** When the bridge starts, and when you press **Remove
  leftover virtual wheel**, it removes every device that looks like a G29, a real one included.
  Unplug a real G29 first if you have one.
- **GeForce NOW can change.** It decides which wheels it accepts from a list NVIDIA downloads,
  and an update could stop this working.

## Uninstall

**Windows**

1. Open the app, go to Settings and press **Remove leftover virtual wheel**.
2. Close the app and delete its folder.
3. Your settings are in `%APPDATA%\moza-g29-bridge`; delete that folder too if you like.

The virtual wheel drivers stay installed. The usbip-win2 driver may show in Settings > Apps as
**USBip**, where you can uninstall it if nothing else uses it.

**Linux**

```bash
~/.local/share/moza-g29-bridge/uninstall.sh
sudo rm /etc/udev/rules.d/70-moza-g29-bridge.rules /etc/modules-load.d/vhci-hcd.conf
```

The first line removes the app and its menu entry. The second removes the two system files that
setup added. Your settings are in `~/.config/moza-g29-bridge`.

## Disclaimer

This is an independent project. It isn't made, endorsed or supported by MOZA Racing, Logitech
or NVIDIA. MOZA, Logitech, G29, NVIDIA and GeForce NOW are trademarks of their owners. Use it
at your own risk: it installs drivers and creates a virtual USB device on your PC.

## Credits and license

- [hicwic/g25-w11-driver](https://github.com/hicwic/g25-w11-driver): the virtual G29 approach,
  the GeForce NOW findings, and the captured force-feedback traffic this bridge is tested
  against. No code is copied from it.
- [HIDMaestro](https://github.com/hifihedgehog/HIDMaestro) (MIT): the virtual wheel on Windows.
- Linux's `hid-lg4ff` driver: the reference for the Logitech force-feedback format.
- The parts the app is built with, and their licenses, are listed in
  [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

My own code in this repository is under the [MIT License](LICENSE).

## For developers

How it works, how to build it from source, the command-line tool and the design notes are in
[docs/DEVELOPING.md](docs/DEVELOPING.md).
