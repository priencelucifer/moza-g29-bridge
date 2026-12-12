# MOZA G29 Bridge

**Use your MOZA wheel on GeForce NOW.**

GeForce NOW doesn't support MOZA wheels, but it does support the Logitech G29. This free app
makes your MOZA wheel look like a G29 to your PC, and sends the game's force feedback back to
your wheel.

![The app while it runs](docs/screenshots/6-home-running.png)

> **Early test version.** It works with my MOZA R3 on Windows 11, and Windows sees the wheel as
> a G29. I haven't finished a real GeForce NOW race with it yet. See [Good to know](#good-to-know).

## Will it work for me?

| You have | Works? |
| --- | --- |
| MOZA R3 on Windows 11 | Yes, tested |
| Another MOZA wheel base (R5, R9, R12, R16, R21...) | Should work, not tried yet |
| Pedals plugged into the wheel base | Yes |
| Pedals with their own USB cable | Not yet |
| Linux | Should work, not tried on a real PC yet |

Tried it with another wheel? Please [open an issue](../../issues) and say how it went.

## Before you start (Windows)

You need:

1. **Windows 11** (64-bit).
2. **MOZA Pit House**, open while you play. In Pit House, set the wheel rotation to **900°**.
3. **Smart App Control turned off**: Windows Security > App & browser control > Smart App
   Control. Otherwise Windows blocks the app, because it isn't signed. Turning it off lowers
   your PC's protection against unknown programs, so it's your call.
4. **GeForce NOW**, the app or in your browser.

You don't need Logitech G HUB, and you don't need to install .NET.

## Install and use on Windows

**First time**

1. **Download** the Windows zip (`...-windows-x64.zip`) from the [Releases page](../../releases).
2. **Unzip it** to a folder you'll keep, such as `C:\MozaG29Bridge`: right-click the zip and
   choose **Extract All**. Don't run the app from inside the zip.
3. **Open Pit House** and plug in your wheel.
4. **Open `MozaG29Bridge.exe`** in that folder.
   - If you see **"Windows protected your PC"**, click **More info**, then **Run anyway**.
   - Click **Yes** when Windows asks if the app can make changes.
5. **Follow the setup.** Turn the wheel and press each pedal when it asks; the app works out the
   rest. If it asks for the **G29 profile**, press **Download it**.
6. **Press Start.** The first time, it installs two drivers. Allow them if Windows asks.

![Setup checks your PC](docs/screenshots/1-setup-check-computer.png)

**Every time you play**

1. Open Pit House.
2. Open MOZA G29 Bridge and press **Start**.
3. Open GeForce NOW and play. If a game asks which wheel you have, pick **Logitech G29**.
4. Press **Stop**, or close the app, when you're done.

Each game decides whether it supports wheels at all, so a few may not see it.

## Check your wheel before playing

Press **Test wheel and pedals** on the home screen. You'll see the steering and pedals move, and
the app plays short force-feedback tests and tells you if anything is backwards. Fixes are saved
automatically.

![Test screen](docs/screenshots/8-test.png)

## Something wrong?

| Problem | Fix |
| --- | --- |
| Windows blocks the app and there's no **Run anyway** | Smart App Control is on. Turn it off (see [Before you start](#before-you-start-windows)). |
| "The app needs Administrator rights" | Close the app, open it again and click **Yes**. |
| "Your MOZA wheel wasn't found" | Switch the wheel on, check that Pit House sees it, wait a few seconds and press **Start** again. |
| GeForce NOW doesn't see the wheel | Settings > **Remove leftover virtual wheel**, then press **Start** again. Always start the app before GeForce NOW. |
| The wheel pulls the wrong way | Settings > **Reverse the force**. |
| A pedal looks pressed when you're not touching it | On the test screen, tick **Backwards** for that pedal. |
| "The G29 profile file is missing" | Settings > **Run setup again**, then **Download it**. Needs internet. |
| The drivers won't install | **Memory integrity** may be blocking them (Windows Security > Device security > Core isolation). Not confirmed yet. |

Still stuck? [Open an issue](../../issues) and paste in the details the app shows.

## Linux

You need a 64-bit Intel or AMD PC with a desktop such as Ubuntu, Fedora or Mint. For force
feedback you need Linux **6.15 or newer** (check with `uname -r`); older versions still give you
steering and pedals. Set the wheel to **900°** first, in Pit House on Windows or with a Linux
tool such as Boxflat.

**First time.** Download the file for your Linux from the [Releases page](../../releases) and
install it:

| Your Linux | Download | Install it with |
| --- | --- | --- |
| Ubuntu, Linux Mint, Debian | `moza-g29-bridge_..._amd64.deb` | `sudo apt install ./moza-g29-bridge_*_amd64.deb` |
| Fedora | `moza-g29-bridge-...x86_64.rpm` | `sudo dnf install ./moza-g29-bridge-*.x86_64.rpm` |
| Anything else | `moza-g29-bridge-...-linux-x64.tar.gz` | Extract it, open a terminal in that folder and run `./install.sh` |

Run the command in a terminal opened in your Downloads folder. Then:

1. Unplug the wheel and plug it back in.
2. Open **MOZA G29 Bridge** from your app menu and follow the setup. If you used the `.tar.gz`,
   press **Set it up** first; it asks for your password once.

**Every time:** open the app and press **Start** (it asks for your password), then open GeForce
NOW. Press **Stop** when you're done.

<details>
<summary>Linux problems</summary>

| Problem | Fix |
| --- | --- |
| No force feedback | Check `uname -r`: you need 6.15 or newer. |
| "The virtual USB driver couldn't be loaded" | On Ubuntu, run `sudo apt install linux-modules-extra-$(uname -r)`, restart, and press **Set it up** again. |
| "The app isn't allowed to read the wheel" | Press **Set it up**, then unplug the wheel and plug it back in. |
| No password prompt appears | The app needs `pkexec` (polkit). Desktop Ubuntu, Fedora and Mint have it. |

</details>

## Good to know

- **It's an early test version.** Not tried yet: a real GeForce NOW race, other MOZA bases, a
  real Linux PC, Windows 10, and Memory integrity turned on. If you try any of these, an
  [issue](../../issues) saying what happened helps a lot.
- **It installs two drivers on Windows**: a virtual wheel driver from
  [HIDMaestro](https://github.com/hifihedgehog/HIDMaestro), signed with its own certificate that
  it adds as trusted, and the [usbip-win2](https://github.com/vadimgrn/usbip-win2) virtual USB
  driver, signed by Microsoft. Only use the app if you're OK with that.
- **Unplug a real Logitech G29 first**, if you own one. The app removes every G29-looking device
  when it starts, a real one included.
- **Keep Pit House open** while the app runs.
- **GeForce NOW can change** which wheels it accepts at any time, and an update could stop this
  working.

## Uninstall

**Windows:** open the app, go to Settings and press **Remove leftover virtual wheel**. Close the
app and delete its folder. Your settings are in `%APPDATA%\moza-g29-bridge` if you want to delete
them too. The drivers stay installed; the USB one shows in Settings > Apps as **USBip**, where you
can uninstall it.

<details>
<summary>Linux</summary>

- Installed from the `.deb`: `sudo apt purge moza-g29-bridge`
- Installed from the `.rpm`: `sudo dnf remove moza-g29-bridge`
- Installed from the `.tar.gz`:
  ```bash
  ~/.local/share/moza-g29-bridge/uninstall.sh
  sudo rm /etc/udev/rules.d/70-moza-g29-bridge.rules /etc/modules-load.d/vhci-hcd.conf
  ```

Your settings are in `~/.config/moza-g29-bridge` if you want to delete them too.

</details>

## Disclaimer

This is an independent project, not made, endorsed or supported by MOZA Racing, Logitech or
NVIDIA. MOZA, Logitech, G29, NVIDIA and GeForce NOW are trademarks of their owners. Use it at your
own risk: it installs drivers and creates a virtual USB device on your PC.

## Credits and license

- [hicwic/g25-w11-driver](https://github.com/hicwic/g25-w11-driver): the virtual G29 idea, the
  GeForce NOW findings and the force-feedback recordings this app is tested against. No code is
  copied from it.
- [HIDMaestro](https://github.com/hifihedgehog/HIDMaestro) (MIT): the virtual wheel on Windows.
- Linux's `hid-lg4ff` driver: the reference for Logitech's force-feedback format.
- Everything else the app is built with, and their licenses:
  [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

My own code is under the [MIT License](LICENSE).

**Developers:** how it works, building from source and the command-line tool are in
[docs/DEVELOPING.md](docs/DEVELOPING.md).
