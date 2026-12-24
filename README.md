# H.I.B

**Your Android phone and your computer, working as one.** Notifications, calls, clipboard, files,
music, the phone's screen on your PC, and **Flick**: point your phone at a screen and throw a photo, file or
link onto it. Made by Haitham Hamid.

This repository is the **Windows app**. The phone app lives at
[jumhi/hib-android](https://github.com/jumhi/hib-android).

## Get started (5 minutes)

You need: a Windows 10/11 PC and an Android phone (Android 11+), on the same Wi-Fi.

1. **On the phone:** download the latest `H.I.B.apk` from
   [hib-android releases](https://github.com/jumhi/hib-android/releases/latest) and open it.
   - Allow your browser to install apps when Android asks.
   - Samsung: if it says the app is blocked, turn off **Settings › Security and privacy › Auto Blocker**
     for a moment, install, then turn it back on.
2. **On the PC:** download `H.I.B-Setup.exe` from
   [the latest release](https://github.com/jumhi/hib-windows/releases/latest) and run it.
   - SmartScreen may say "Windows protected your PC" (the app isn't signed by a company):
     click **More info › Run anyway**.
   - Click **Install**. H.I.B goes to the Start menu and to **Settings › Apps**, where you can
     uninstall it like any app. No administrator rights needed.
   - When Windows Firewall asks, allow **Private networks**.
3. **Add your phone:** open H.I.B on the phone, press **Scan**, and point its camera at the code on the PC.
4. **Your phone's screen on the PC (optional):** press your phone on the desk, then **Connect its screen**. H.I.B shows
   what to do, step by step, and ticks each step when your phone has done it. There is nothing else to install:
   1. **Developer options:** press **Show me on the phone**, then tap **Build number** 7 times.
   2. **Wireless debugging:** press **Open it on the phone** and switch it on (tap **Allow** if the phone
      asks about the network).
   3. **Pair this PC:** on the phone, **Wireless debugging › Pair device with QR code**, and scan the code
      on the PC. Or choose **Use a pairing code instead** and type the 6 digits the phone shows.
   4. Press **Open its screen**. You only do this once for each PC.

If a new version doesn't suit you: **Start › Go back to the H.I.B from before**. Your settings and phones stay.

## What you get

- **A desk with your devices on it, in 3D:** this PC with its own monitors at their real shape, your phone, your
  MacBook and your other PCs. Press one to go to it, drag it to turn it around, drop files on it
- Your phone's notifications on the PC, with replies and buttons, and quiet while you play a game
- Calls, music, battery, and one clipboard for all of them
- **Flick:** point your phone at the PC, or at one of its monitors, and throw anything onto it. Several things land
  as one stack that fans out when you press it. Throw files back to the phone or to your other computers
- Send files and text between the phone and every computer
- **One mouse and keyboard for your computers:** push the mouse over the edge towards the other computer and go on
  there, typing included. Drag files across too. Games keep the mouse, and Ctrl+Alt+Shift+L or Scroll Lock keeps it on one computer
- **Arrange screens:** put your computers where they really stand, and the mouse goes the same way
- **Lock screen and admin windows** (Settings › Mouse and monitor, off until you set it up): the phone and your other computers can type your Windows password at the lock screen, also
  after a restart, and answer "allow this app?". The phone's fingerprint can type it for you. You allow each device once, at the PC, by comparing six digits; a sealed line of its own carries it. Not on PCs that
  a school or a company manages.
- **Wake a PC** from your other computer, or from the phone when it's away and something at home is on. The PC has to allow it (adapter and BIOS); "Test it" shows whether it works
- **Point to act:** point the phone at a computer, and its buttons, its remote control and its music are on the phone
- **This PC on your phone:** see its screen live, use the phone as a touchpad, and the keyboard comes up when you tap
  a text box. It works away from home too, with Tailscale
- The phone's screen in a window, phone apps in their own windows, and the phone's sound on the PC
- Find the phone, or ring it
- **Assistant:** tell it what to do, by voice or in writing, and it uses your phone, this PC or your other computers, step by step.
  It finds files on any of them and sends them to any other
- Take a picture with the phone, and it lands here, ready to paste

## Credits and licence

- Works with the H.I.B Android app, a modified build of
  [AirSync](https://github.com/sameerasw/airsync-android) by Sameera Sandakelum (sameerasw)
  (MPL 2.0 with additional terms). H.I.B is not affiliated with or endorsed by AirSync.
- Bundles [scrcpy](https://github.com/Genymobile/scrcpy) and adb — see
  [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
- This Windows app: Mozilla Public License 2.0 ([LICENSE](LICENSE)).

---

# For developers

## Build, test, publish

```sh
export DOTNET_ROOT=/opt/homebrew/opt/dotnet/libexec   # macOS dev box only
dotnet build HIB.sln
dotnet test tests/HIB.FakePhone
dotnet publish src/HIB/HIB.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o out/win-x64
```

Release assets (portable zip + installer) in one go, into `dist/` (nothing is uploaded):

```sh
tools/publish-release.sh          # add --test to run the tests first
# dist/HIB-Windows.zip   H.I.B\HIB.exe + tools\ + README.txt (portable, unzip and run)
# dist/H.I.B-Setup.exe   the same app with tools\ embedded (-p:HibSetup=true); run it to install
# dist/SHA256SUMS.txt
# dist/older/<version>/ what was there before
```

## Install / uninstall (per user, no admin)

`H.I.B-Setup.exe` (any exe name containing "setup", or `HIB.exe --install`) opens a small Setup window instead of the app:
it runs the new file with `--check` first and stops there if it can't run on this PC. Then it closes a running H.I.B (a `{"quit":true}` on the `--send-to` pipe, then ends older copies), keeps the old exe in `before\` (with a copy of the settings and a Start menu entry that puts it back), copies `HIB.exe` and the
tools to `%LOCALAPPDATA%\Programs\H.I.B\`, adds `H.I.B.lnk` to the Start menu (and optionally the desktop), re-points
Start with Windows and the Explorer "Send to" shortcuts at the installed exe and registers
`HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\H.I.B` so it shows in Settings › Apps. A newer Setup updates in
place; `%APPDATA%\HIB` (settings, pairings) is never touched. An unzipped copy shows "Install H.I.B on this PC" in
Settings › General.

`HIB.exe --uninstall` asks first ("Also delete my settings and pairings" is off by default), then removes the Run entry,
shortcuts, Send to entries and the uninstall key; the folder goes once the process has exited (a hidden `cmd` retrying
`rmdir`). `--uninstall --quiet` / `--install --quiet` skip the window. The logic is in `src/HIB/Core/Install`.

The app also runs on macOS/Linux for development. Windows-only bits (Start with Windows, firewall rules, native mDNS, clipboard change counter, cursor position) are guarded with `OperatingSystem.IsWindows()`.

## Test mode / environment variables

| Variable | Effect |
|---|---|
| `HIB_PORT` | WebSocket port (default 6996). Setting it also turns discovery off and skips the single-instance lock. |
| `HIB_NO_DISCOVERY=1` / `HIB_TEST=1` | No mDNS / UDP presence. |
| `HIB_DISCOVERY=1` | Force discovery on (even with `HIB_PORT`). |
| `HIB_DATA_DIR` | Data folder (default `%APPDATA%\HIB`: `hib-desktop.json` with key/name/id and settings, `hib-desktop.last.json` its last good copy, `AppIcons\`, `incoming\`, `flick-screens.json`). |
| `HIB_DOWNLOADS_DIR` | Where received files go (default `%USERPROFILE%\Downloads`). |

Driving a running app with the fake phone:

```sh
HIB_PORT=16996 dotnet run --project src/HIB
# Pair screen → Advanced → "Show code text", copy it:
HIB_QR='airsync://…' HIB_HOLD_SECONDS=30 dotnet test tests/HIB.FakePhone --filter Drive_running_app
```

`HIB_SCREENSHOT_DIR=/some/dir dotnet test tests/HIB.FakePhone --filter "UiSnapshotTests|SetupWindowTests"` renders every page (and the Setup window) headlessly to PNG; `HIB_INSTALL_ROW=portable|installed` shows the Settings install/uninstall row on any OS.
`HIB_DESIGN_DIR=/some/dir dotnet test tests/HIB.FakePhone --filter DesignShotsTests` renders every screen at 2× with a fake phone (the `docs/design/windows-*.png` images).

## Windows Firewall

The phone must reach the PC on **TCP 6996** (WebSocket) and should be able to send/receive **UDP 8889** (presence / wake-up) and **UDP 5353** (mDNS). On first launch Windows usually shows its own "allow access" prompt; tick **Private networks**.

If that prompt was dismissed, open **Settings › Pair a phone › Advanced → Allow through firewall**. H.I.B then runs, after a UAC prompt (and only when you click the button):

```
netsh advfirewall firewall delete rule name="H.I.B"
netsh advfirewall firewall add rule name="H.I.B" dir=in action=allow program="<path>\HIB.exe" enable=yes profile=private,domain
netsh advfirewall firewall add rule name="H.I.B" dir=in action=allow protocol=TCP localport=6996 enable=yes profile=private,domain
netsh advfirewall firewall add rule name="H.I.B" dir=in action=allow protocol=UDP localport=8889 enable=yes profile=private,domain
netsh advfirewall firewall add rule name="H.I.B" dir=in action=allow protocol=UDP localport=5353 enable=yes profile=private,domain
```

To remove them: `netsh advfirewall firewall delete rule name="H.I.B"` (elevated). If the Wi-Fi network is marked **Public**, either switch it to Private in Windows settings or add `public` to the profiles.

## adb / scrcpy (Settings › Mirroring & ADB, audio, assistant)

`HIB.Features`' `AdbLocator` looks in `<exe dir>\tools` first, then PATH, the Android SDK, winget/scoop/choco installs.
The released zip and H.I.B-Setup.exe bundle scrcpy 5.0.1 win64 (SHA-256 b12a2c4e…27a5, checked against the release's SHA256SUMS.txt). To bundle them in a local build, unzip the official scrcpy win64 release (it includes `adb.exe`) into `<repo>/tools/win-x64/`; a
`win-x64` publish copies that folder to `out/win-x64/tools/` next to `HIB.exe` (never into the single file); the Setup build
(`-p:HibSetup=true`, its own `obj/setup`, `bin/setup`) embeds it as the `HIB.Tools.zip` resource instead and unpacks it to
`%LOCALAPPDATA%\Programs\H.I.B\tools\`. Override the folder with `-p:HibToolsDir=…`.
Without it, Settings › Mirroring & ADB shows `winget install Genymobile.scrcpy` with a Copy button.
