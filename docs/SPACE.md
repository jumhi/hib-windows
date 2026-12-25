# H.I.B Space: phone, Mac and PC as one set of devices

This document is the shared design for the phone (Android), the Mac app and the Windows app.
All three must follow it exactly so they work together. It extends `docs/PROTOCOL.md`
(section numbers like §6.9 refer to that file).

## 0. Why

The owner's complaints, verbatim in spirit:
- "Connected, but connected poorly": sharing a file from one place to another doesn't work or the app
  "doesn't understand" where it should go.
- Flick doesn't know where to go. It might be meant for the phone, the Mac or the Windows PC.
- Play: "If I want to play on the Mac or on Windows, it should know."
- Never write "Flick to Mac". It is just **Flick**. It might be going to Windows.
- A flick that lands on Windows doesn't pop up the way it does on the Mac.
- The UI must make all of this obvious.

## 1. Ideas (what the user sees)

1. **Every device knows every device.** The phone introduces the computers to each other. Each app
   shows the same list: the phone and every computer, with live status. Each entry has a name, an icon
   (phone, laptop for Mac, desktop monitor for Windows) and an **In use** badge on the computer being
   used right now.
2. **Computers talk directly.** Once the phone has introduced them, the Mac and the PC open a direct,
   encrypted link over the local network ("peer link", §3.3). Files between computers go **direct**,
   which is fast and works even when the phone is away. If there's no direct link, they go **through
   the phone** (the existing §6.22 relay).
3. **The app knows which computer you are using.** Each computer reports keyboard/mouse activity.
   When nothing else is said, Flick, Play and Send go to the computer you are using now.
4. **One target rule everywhere.** Each step is used only when the one before it doesn't decide:
   1. an explicit pick by the user
   2. **aim** (phone only: the computer the phone points at)
   3. the computer **in use**
   4. the last one used
   5. the primary computer
5. **Flick goes where the phone points (§7).** No buttons to switch device.
   - **On the phone:** point the phone at a screen (the Mac's, the PC's, any of their monitors) and
     throw. That screen glows while you point at it, and the card lands on it. A one-time "Point setup"
     runs by itself the first time: each screen lights up in turn and you point at it for a second.
   - Not pointing at any screen → the target rule (in use, then last used, then primary).
   - Anything can be flicked: photos, videos, any file, links, text, the clipboard.
   - **On a computer:** dragging a file brings up a shelf of device bubbles at the top of the screen.
     Dropping (or throwing) the file on a bubble sends it there.
   - **Arrival:** the same flying card, on the Mac and on Windows. On the phone it arrives as a rich
     notification with a preview.
6. **Play on…:** phone audio plays on exactly one computer, by default the one in use. Starting it on
   one computer stops it on the others.
7. **Words:** "Flick", "Send to…", "Play on…", "Devices", "In use", "Direct", "Through phone".
   - Never "Flick to Mac" or "Play on Mac" on the phone.
   - Use the real device name where you can ("Play on Haitham's MacBook"), otherwise "computer".

## 2. Identity

- A computer's id is its desktop name, the same as in §6.22 (`macInfo.name`). The phone's id is `"phone"`.
- Platforms are `mac`, `windows` and `android`. Device icons:
  - phone: smartphone
  - mac: laptop
  - windows: desktop monitor
- Comparing ids (for tie-breaks) is lexicographic over UTF-8 bytes.

## 3. Wire protocol additions

All JSON is the normal envelope `{"type": "...", "data": {...}}`, encrypted as in §3.

### 3.1 `desktopActivity` D→P (and peer→peer, as `peerActivity`)

```json
{"type":"desktopActivity","data":{"inUse":true,"idleSeconds":3}}
```
- `inUse` means there was user keyboard or mouse input in the last **90 s** and the screen is not locked
  or asleep (if that can be detected).
- `idleSeconds` is the time since the last input.
  - Mac: `CGEventSource.secondsSinceLastEventType(.hidSystemState, eventType: CGEventType(rawValue: ~0)!)`.
  - Windows: `GetLastInputInfo`.
  - Other systems: always send `inUse:false, idleSeconds:-1`.
- When to send:
  - right after the handshake
  - whenever `inUse` flips (check every 2 s)
  - every 30 s as a heartbeat (not while the phone sleeps, §17)
- The phone stores `inUse` and `lastActiveAt = now - idleSeconds` for each computer.
- Old phones ignore it.

### 3.2 `desktopsList` P→D (extended §6.22)

```json
{"type":"desktopsList","data":{
  "you":"Office PC",
  "phone":{"id":"phone","name":"Haitham's S26","model":"SM-S948B","battery":80,"charging":false},
  "space":{"key":"<base64 of 32 random bytes>","v":1},
  "inUse":"Haitham’s MacBook",
  "playingOn":null,
  "desktops":[
    {"id":"Haitham’s MacBook","name":"Haitham’s MacBook","platform":"mac","type":"MacBook Pro",
     "connected":true,"inUse":true,"idleSeconds":4,"ips":["10.107.0.216"],"port":6996}
  ]}}
```
Every field from §6.22 stays the same. The new fields are:

- `you`: the recipient's own id as the phone sees it. As before, the recipient never appears in `desktops`.
- `space.key`: the **space key**. The phone makes it once: 32 bytes from SecureRandom, stored in its
  preferences, the same for every computer. It changes only if the user resets H.I.B on the phone.
  - It is only ever sent inside the encrypted per-computer channel.
  - Computers store it as a secret: Keychain on the Mac, DPAPI on Windows. Never log it.
- `inUse`: the id of the computer the phone considers in use, or `null`. This is the connected computer
  with `inUse:true` and the newest `lastActiveAt`. It may be the recipient itself.
- `playingOn`: the id of the computer playing the phone's audio, or `null`.
- In each desktop entry:
  - `inUse` and `idleSeconds` come from that computer's last `desktopActivity`.
  - `ips` lists the address the phone's session to that computer uses first, then any other IPs the
    phone knows for it (from its QR code or discovery).
  - `port` is that computer's WebSocket port.
- When it is sent:
  - on `desktopsRequest`
  - pushed to every connected computer ~0.8 s after any computer connects or drops
  - pushed whenever `inUse` or `playingOn` changes (debounced 1 s)

### 3.3 Peer link (computer ↔ computer, direct)

- **Endpoint:** `ws://<ip>:<port>/peer` on each computer's **existing** WebSocket server, which gains a
  second path. The `/socket` behaviour for phones does not change at all.
- **Encryption:** AES-256-GCM with the raw 32-byte **space key**. Framing is the same as with the phone:
  text frames carrying `base64(nonce12 ‖ ciphertext ‖ tag16)`.
- **Hello:** the client sends `peerHello` first, and the server answers with its own `peerHello`:
  ```json
  {"type":"peerHello","data":{"id":"Office PC","name":"Office PC","platform":"windows","type":"Windows PC",
    "port":6996,"ips":["10.107.0.40"],"v":1}}
  ```
  If the server can't decrypt a first frame within 5 s, it closes with code 4003.
  A computer that has no space key yet refuses `/peer` connections.
- **Dialling:**
  - Each computer keeps a list of **known peers**: everything the phone listed in `desktopsList`, plus
    every `peerHello` received.
  - The list is saved with the space key: `{id, name, platform, type, ips, port, lastSeen}`.
  - For each known peer with no live link, the computer dials all of its `ips` in parallel and keeps the
    first that opens.
  - Retries back off: 5 s, 10 s, 20 s, up to 60 s. Any `desktopsList` or `peerHello` resets the backoff.
  - Remembered peers are dialled at app start, so computers link up **without the phone**.
- **Duplicates:** keep at most one link per pair of computers. If a second one opens, both sides keep the
  link whose **client** id sorts lower and close the other with code 4009 ("duplicate"). Both sides
  compute this the same way.
- **Keepalive:** `{"type":"ping"}` every 10 s, answered with `pong`. Drop the link after 30 s with no frames.
- **Messages on the link:**
  - `peerHello`, `ping`, `pong`, `peerDiag` / `peerDiagLog` (below)
  - `peerActivity` (same data as `desktopActivity`, §3.1): send it on link-up, on change and every 30 s
  - `peerLook` (§21): what this computer looks like, on link-up and on change
  - **Files**, using the §6.9 sender and receiver exactly, with the peer link as the socket:
    1. The sender first sends `flickStart`:
       `{id, kind: image|video|file (from the mime type), name, mime, size, thumbnail?, from: <sender name>,
       fromPlatform, exitXRatio: 0.5, velocity: 1800, angle: 0}`
    2. Then `fileTransferInit` with `flickId = id`, `relayFrom = <sender name>` and `relayFromPlatform`.
    3. Then the chunks, acks, `fileTransferComplete` and `transferVerified` (or `fileTransferCancel`).
    4. The receiver handles it exactly like a relayed Flick (§6.22, "Receiving a relayed file"): a card
       flies in saying "From <name>", and the file goes to the Flick destination.
  - **Text or a link:** `flickStart {id, kind: "text"|"link", text, from, fromPlatform}`. The receiver
    shows the card. A link opens if auto-open is on; text is copied.
  - **Not sent on the link:** `clipboardUpdate`. Copies go straight to the other computers as `clip` (§26).
  - **Diagnostics (read another computer's log):**
    - Request: `{"type":"peerDiag","data":{}}`
    - Reply: `{"type":"peerDiagLog","data":{"version":"4.1.0","text":"<the last 256 KB of the log>"}}`
    - Answered only on an authenticated link, after a valid `peerHello`. Before the hello it is ignored
      like every other message.
    - `text` is UTF-8, starts at a line boundary, and is scrubbed of the pairing key, the space key, API
      keys and anything key- or token-shaped.
    - On Windows the log is `%LOCALAPPDATA%\H.I.B\logs\hib.log` (or `$HIB_DATA_DIR/logs/hib.log`): at most
      2 MB plus one rotation (`hib.log.1`). It holds the ADB console, scrcpy command lines and output, and
      the app trace.
- **Sending a file from one computer to another:**
  1. Use the direct link if it is up.
  2. Otherwise relay through the phone (§6.22 `relayTo`).
  3. Otherwise report "<name> isn't reachable".
- The UI shows the route as **Direct** or **Through phone**.

### 3.3.1 Peer beacon (finding each other again without the phone)

Why: a network (home Wi-Fi, a new DHCP lease) hands the computers new addresses. Known peers then hold
stale `ips`, and only the phone's `desktopsList` refreshed them. With the phone away or on another Wi-Fi,
two computers on the same network never linked.

- **Port:** UDP **8889**, the presence port (the Windows firewall rule already allows it). Phones act only
  on `presence`/`bye`, so they ignore this type.
- **Packet** (plain JSON, not encrypted, nothing secret, under 1 KB):
  ```json
  {"type":"peerBeacon","v":1,"id":"<the peerHello id>","platform":"mac|windows","port":6996}
  ```
  There is no address list: the receiver uses the packet's **source address** only.
- **Sending** to `255.255.255.255:8889` and to each IPv4 adapter's subnet broadcast:
  - a burst of 3, 100 ms apart, at start, on a network change and on wake from sleep, when this computer
    has a space key (a computer may skip the burst while every known peer is linked). Where there is no
    wake event, a 10 s tick that arrives late counts as a wake;
  - then one every **10 s** (rarer the longer it takes, §17) while this computer has a space key and at least one known peer with no live
    link (every 5 minutes while the linked phone sleeps, §17). Silent otherwise.
- **Receiving** runs all the time, whether or not the phone is connected:
  - Ignore your own id, and ids that aren't known peers (new computers still come from the phone). Ids
    compare case-insensitively, as everywhere else; use the peer's id as stored.
  - Ignore a packet of 1 KB or more (and don't send one: skip the beacon if the id is that long). Don't
    reject on `v`, so later versions can add fields.
  - Ignore a source address that isn't a private IPv4 address (10/8, 172.16/12, 192.168/16), and ignore
    your own addresses.
  - If that peer already has a live link, do nothing.
  - Otherwise: put the source address **first** in that peer's `ips` (and take `port` if it is
    1–65535), save, and reset that peer's backoff so it is dialled now. Then answer **once** with a
    unicast beacon to the source address (at most once per 5 s per address, and only with a space key),
    so the other computer learns this one's new address too. Two unlinked computers therefore trade
    beacons about every 5 s until the link comes up.
  - Log `[peer] beacon from <id> at <ip>: dialling` once per new (id, address) pair.
- The link itself is still authenticated by the space key, so a forged beacon costs one failed dial.

### 3.4 Flick to the phone (D→P)

- **Files:** the computer first sends `flickStart` D→P:
  `{id, kind, name, mime, size, thumbnail?, from: own name, fromPlatform}`.
  - `thumbnail` is a base64 JPEG of at most 64 KB, for images (and video posters if easy).
  - Then it does the normal phone-receive transfer (§6.22, without `relayTo`) with `fileTransferInit.flickId = id`.
- **Text or a link:** `flickStart {id, kind: "text"|"link", text, from, fromPlatform}`.
- **What the phone does:**
  - While a file arrives, it shows a progress notification.
  - When the file finishes, it shows a heads-up notification titled **"Flick from <from>"**:
    - For images, a BigPicture preview.
    - Actions **Open** and **Share**; tapping the notification opens the file.
  - For text: it copies the text and notifies "Copied from <from>".
  - For a link: it notifies with an **Open** action.
- Old phones ignore `flickStart` D→P, and the file still arrives.

### 3.5 Play on… (extends §6.11)

- Phone audio plays on **at most one computer**.
- **Phone "Play on X":** send `phoneAudioControl {action:"start"}` to X and `{action:"stop"}` to every
  other connected computer. Set `playingOn = X`.
- **Computer "Play here"** (a button on the computer):
  1. The computer starts its own scrcpy audio, as today.
  2. It sends `phoneAudioState {active:true}`.
  3. When the phone gets `phoneAudioState active:true` from X, it sends `phoneAudioControl {action:"stop"}`
     to every other computer and sets `playingOn = X`.
  4. `active:false` from the computer playing sets `playingOn = null`.
- The phone's own Play control defaults to the target rule (§1.4): the computer in use.
- Computers show "Playing on <name>" when `playingOn` is another computer, and offer "Play here".

### 3.6 Flick from the phone

- The phone sends `flickStart` and the transfer to the chosen computer only.
- `flickStart` gains `screen` (§7.4): the id of the screen to land on. It still carries
  `heading`/`elevation` for computers that don't know `screen`.

## 4. The phone app (Android)

### Flick screen
- **Title:** "Flick". The subtitle names where it goes now: "→ <computer> · <screen>" (screen part only
  when that computer has more than one screen).
- The target is **where the phone points** (§7). There is no tap-to-pick and no drag-direction
  picking: the device bubbles across the top are indicators only (the target one glows).
- Opening Flick runs **Point setup** (§7.5) first when it is needed.
- The in-app Flick card offers **Photos & videos**, **Files** (any type) and **Clipboard**.
- The share sheet accepts anything (already `*/*`).

### Devices card
- The "Your computers" card becomes **"Your devices"**: each computer with its state
  (Connected, In use, Off, Offline) and Add computer.

### Receiving
- Flicks from computers arrive as in §3.4.

### Play on…
- Available in the app: the media card, or wherever "Play on Mac" used to be.
- A Quick Settings tile **"Play on computer"**:
  - Tap plays on the target-rule computer, or stops if already playing.
  - Long-press opens a chooser.
- Show "Playing on <name>".

### Words
- Remove every user-visible "Mac" that really means "the computer": strings, Kotlin literals and
  notifications. Use the device's name or "computer".
- "Flick to Mac" becomes "Flick".

### Space key
- Generate it and send it as in §3.2.

## 5. Computers (Mac and Windows), shared UX

### Devices tab
A tab in the main window's top tab pill, between Apps and Settings. It shows a card for:
- the phone
- each other computer
- this computer, small and last, labelled "This Mac" / "This PC"

Each card shows:
- an icon, the name and the model
- status: **Connected / In use / Offline**
- the route: **Direct / Through phone**
- battery, for the phone
- "Playing" if it is playing phone audio

Each card is a **drop target**: dropping files on it sends them there. It also has these buttons:
- **Send files…**
- **Send clipboard**: a text flick, per §3.3 or §3.4
- for the phone: **Ring**
- for this computer: **Play phone audio here** / **Stop**

### Flick shelf
- **Mac:** when the user starts dragging files anywhere, a glass shelf of device bubbles slides down
  from the top-centre of the screen under the pointer.
  - Detect this with a global `.leftMouseDragged` monitor plus a change in `NSPasteboard(name: .drag)`'s
    `changeCount` that includes file URLs.
  - Dropping on a bubble sends the files.
  - The shelf hides when the drag ends.
- **Windows:** a slim always-on-top glass pill at the top-centre of the primary screen, about 120×10 px
  and translucent.
  - When a drag enters it, it grows into the full shelf of bubbles. Dropping on a bubble sends.
  - It also hides itself while a full-screen app is in front.
  - Also add Explorer **Send to** entries: `.lnk` shortcuts in `%APPDATA%\Microsoft\Windows\SendTo`
    named "H.I.B – <device name>", which run `HIB.exe --send-to "<id>" <files…>`.
    - A running H.I.B receives the request through a named pipe; otherwise H.I.B starts and then sends.
    - Keep the shortcuts in sync with the device list.

### Incoming Flick card
- The same visual and motion as the Mac's (`airsync-mac/Core/Flick/FlickOverlay.swift`,
  `FlickCardContent.swift`, `FlickManager.swift`): the card flies in from the top edge, lands with a
  spring, shows the preview, the name and "From <device>", can be clicked to open and dragged out, and
  then settles.
- Windows must look and behave the same as the Mac.

### Defaults
- "Send to…" with no explicit pick uses the target rule. This computer is never a target of itself.

## 6. Windows look (match the Mac app)

The Windows app must look like the Mac H.I.B app, not like a generic Fluent app. The reference screenshot
of the Mac main window is `docs/design/mac-main.png`. The theme tokens come from
`airsync-mac/airsync-mac/Components/Theme/HIBTheme.swift`:

| Token | Value |
|---|---|
| ink | #090C21 |
| midnight | #111533 |
| panel | #131838 |
| cyan (accent) | #20D9FF |
| lime (connected) | #BAFF38 |
| lavender | #7A6BFF |

- **Window background:** a gradient from top-left to bottom-right: ink → midnight → #0B1A2E.
- **Ambient light:** two big blurred circles, cyan at 18% opacity top-right and lavender at 14%
  bottom-left, plus a faint 34 px grid of cyan lines at 2.5% opacity.
- **Panels:** fill is a gradient from panel at 86% to midnight at 62%, with a 0.8 px stroke gradient
  (cyan 30% → white 8% → lavender 18%), corner radius 20 and a soft shadow.
- **Small caps labels:** cyan with wide letter spacing (for example "LINKED GALAXY").
- **Layout:**
  - **Left column (~300 px):**
    - the linked-phone card: a "LINKED GALAXY" label, the phone name and a lime status dot
    - a tall rounded **phone mockup** filled with the phone's wallpaper (`PhoneDeviceInfo.Wallpaper`) or a
      lavender gradient, containing:
      - a status icon pill at the top
      - a big clock
      - recent app icons
      - a row of quick actions: send file, files, do not disturb, clipboard
      - a pill with battery, volume and music
    - at the bottom, a **Mirror ▾** and a **Desktop ▾** split button
  - **Right side:** a floating glass **tab pill** at the top centre with icon-only tabs: Notifications,
    Apps, Devices, Settings. Content goes below it.
  - When no phone is paired, the left column and tabs give way to a centred pairing (QR) view in the same style.
- **Settings:** a Mac-style settings screen with its own list of sections on the left. Everything that used
  to be a top-level sidebar page lives here: Clipboard, Files, Phone, Webcam & Calls, Search phone,
  Find My, Phone Agent, Flick, Pair, About and so on.

## 7. Point & Flick: screens across every computer

The phone keeps one map of every screen of every computer and where it is (the direction the phone
points to reach it). Pointing picks the computer **and** the screen. The computers light up the screen
being pointed at, so the user sees the target before throwing.

### 7.1 Screen ids
- **Mac:** `FlickScreenPicker.key(for:)` (vendor-model-serial-name).
- **Windows:** the Avalonia `Screen.DisplayName` (e.g. `\\.\DISPLAY1`); if empty, `"x,y,wxh"` of its bounds.
- The phone treats a computer that never sent `screensInfo` (older version) as one screen with id `""`
  ("let the computer choose").

### 7.2 `screensInfo` D→P
```json
{"type":"screensInfo","data":{"screens":[
  {"id":"…","name":"Built-in Retina Display","primary":true,"x":0,"y":0,"w":1512,"h":982}
]}}
```
- Sent right after the computer's `macInfo` on every new phone connection, whenever the displays
  change, and in reply to `screensRequest`.
- `x,y,w,h`: the screen's bounds in the computer's desktop coordinates (points/DIPs, y down on both).
  The phone only uses them to order screens left → right and to name them.

### 7.3 `screensRequest` P→D
`{"type":"screensRequest","data":{}}`. The computer replies with `screensInfo`. The phone sends it to
every connected computer when the Flick screen opens.

### 7.4 `flickAim` P→D and `flickStart.screen`
```json
{"type":"flickAim","data":{"screen":"<id>"}}   // light this screen
{"type":"flickAim","data":{"screen":null}}     // light nothing here
```
- While the phone's Flick screen is open, the phone sends `flickAim{screen:id}` to the computer that
  owns the aimed screen and `flickAim{screen:null}` to any computer it lit before. It re-sends the
  current one every 1.5 s, and sends `null` to all when Flick closes.
- **Aim light (computer):** on that screen, a soft cyan (#20D9FF) glow rising from the bottom edge
  (about 14% of the screen height, fading upward; cards rise from the bottom) and a small pill at the
  bottom centre: "Flick lands here". Click-through, above everything, on every Space/desktop, no focus
  steal. Fades in 150 ms, out 250 ms. Hides by itself 4 s after the last `flickAim` naming it.
  An unknown id lights the main screen.
- `flickStart` gains `"screen":"<id>"`. When that screen exists the card lands on it, overriding the
  computer's own aim/teaching. Otherwise the computer's own rule applies.

### 7.5 `aimSetup` P→D (Point setup)
```json
{"type":"aimSetup","data":{"screen":"<id>","step":1,"total":3,"progress":0.4}}
{"type":"aimSetup","data":{"screen":null}}   // hide
```
- **Point target (computer):** on that screen, a full-screen dim (ink #090C21 at 55%) with a large
  pulsing cyan ring in the centre, "Point your phone here" and "Screen <step> of <total>" under it.
  `progress` (0…1) fills the ring; at 1 the ring turns lime (#BAFF38) with a check, then fades.
  Click-through. Hides on `screen:null` or 6 s after the last update.
- **Phone:**
  - Runs it automatically when Flick opens, there are 2+ screens across the connected computers, and
    any of them has no saved aim. "Point setup again" in Flick settings re-runs it for all.
  - Order: computer in use first, then the others; each computer's screens left → right.
  - For each screen it sends `aimSetup` (to that screen's computer; `null` to the previous computer
    when it moves on) and shows "Point at the glowing screen" with the computer and screen name.
    For an id `""` (older computer) it says "Point at <name>'s screen" instead.
  - Hold-to-capture: while the aim moves less than 3° over the last 0.5 s, progress grows to 1 in
    0.9 s. Moving resets it. At 1: save the aim, haptic, next screen. "Skip" ends setup (target rule).
  - Sends `aimSetup{screen:null}` to every computer when setup ends.

### 7.6 Phone storage and matching
- `hib_flick_screens_v1`: JSON list of `{computer, screen, name, h, e}` (`computer` = desktop name).
  Re-running setup replaces the entries of the screens it captured. The old per-computer aims
  (`FlickAimStore`) are no longer used.
- Live aim: the nearest saved screen of a **connected** computer within 35° (great-circle angle).
  None within 35° → target rule, nothing lit.
- With only one screen in total, there is no setup and no aim: everything goes to that computer.

## 8. ADB setup without a terminal (mirroring, Play here, apps)

Mirroring needs the computer paired with the phone's Wireless debugging once. Finding the phone's
pairing service by mDNS fails on many networks (different subnets, multicast blocked), which forced
the user into PowerShell. The phone can always see its **own** services, so it tells the computer.

### 8.1 `adbSetupState` P→D
```json
{"type":"adbSetupState","data":{"developerOptions":true,"wirelessDebugging":false,
  "connectPort":42789,"pairingPort":null,"pairingName":null}}
```
- `developerOptions` = `Settings.Global.DEVELOPMENT_SETTINGS_ENABLED`, `wirelessDebugging` =
  `Settings.Global "adb_wifi_enabled"`. `connectPort`: the phone's `_adb-tls-connect._tcp` port (NSD on
  the phone). `pairingPort`/`pairingName`: the phone's `_adb-tls-pairing._tcp` service while a pairing
  screen (QR scan or pairing code) is open on the phone, else null.
- Sent after the handshake, whenever any field changes (ContentObserver on the two settings; NSD
  callbacks), and in reply to `adbSetupRequest`. While a computer's setup is open (§8.2 `watch`), the
  phone keeps NSD discovery of both service types running and reports changes within ~1 s.

### 8.2 `adbSetupRequest` D→P
```json
{"type":"adbSetupRequest","data":{"open":"developer"|"wireless"|null,"watch":true}}
```
- `watch:true` starts the fast reporting of §8.1 for 5 min (renewed by each request); `watch:false` stops it.
- `open:"developer"`: help the user turn on Developer options — open About phone → Software
  information (Samsung) / About phone (others) and show "Tap Build number 7 times".
- `open:"wireless"`: open Developer options with Wireless debugging highlighted
  (`:settings:fragment_args_key` = `toggle_adb_wireless`).
- If the app can't start an activity from the background, it posts a high-priority notification
  ("Tap to open Wireless debugging") that opens it.

### 8.3 Pairing on the computer (Windows and Mac)
1. **Set up mirroring** card (instead of any silent failure or terminal instructions), driven by
   `adbSetupState`:
   - Developer options off → "Turn on Developer options" + **Show me on the phone** (`open:"developer"`).
   - Wireless debugging off → "Turn on Wireless debugging" + **Open it on the phone** (`open:"wireless"`),
     and "Allow on this network" when the phone asks.
   - Not paired → a large pairing QR (`WIFI:T:ADB;S:<name>;P:<password>;;`) with "On your phone:
     Wireless debugging → Pair device with QR code". When `adbSetupState.pairingName` equals `<name>`,
     run `adb pair <phoneIp>:<pairingPort> <password>` at once — no mDNS.
   - **Use a pairing code instead**: "Wireless debugging → Pair device with pairing code"; the port comes
     from `pairingPort`, so the user only types the 6 digits.
   - Paired → `adb connect <phoneIp>:<connectPort>` → "Mirroring is ready".
2. `adb mdns services` stays only as a fallback when the phone doesn't send `adbSetupState` (old app).
3. Always the bundled adb; never ask the user to install platform-tools or edit PATH.
4. The Mirror / Desktop / app buttons open this card whenever ADB isn't ready, never a dead end.

## 9. Shared mouse & keyboard ("Roam")

One mouse and keyboard move across the Mac and the PC: push the cursor off the edge that faces the
other computer and it carries on there, typing included. Both computers' own mice/keyboards keep
working; whichever you touch drives. Modelled on Deskflow's mechanisms (reference source:
deskflow-master, GPL-2.0 — learn the mechanism, write our own code; don't transliterate its files).
Everything travels over the existing authenticated **peer link** (§3.3) — no new port, no new trust.

### 9.1 Roles
- **Controller:** the computer whose local physical input pushed the cursor across its edge. It
  captures its own mouse/keyboard (swallowed locally, cursor hidden and parked), tracks a virtual
  cursor on the target and sends events.
- **Target:** injects what it receives. If the target sees local **physical** input (not injected —
  Mac: our event-source marker; Windows: `LLMHF_INJECTED`/`LLKHF_INJECTED` or our `dwExtraInfo`
  marker) while controlled, it sends `ctlRelease` and the controller returns the cursor home.
- Either computer can be the controller at different times (symmetric).
- **Safety:** peer link lost or no pong within 2 s while controlling → release at once (cursor back
  home at the edge it left from, local input un-swallowed). Releasing never needs the network.

### 9.2 Layout (where the other computer is)
- P→D `screenLayout` (phone → every computer; after each handshake and whenever the Point & Flick map
  changes): `{"screens":[{"computer":"<desktop name>","screen":"<id>","h":214.0,"e":8.5}]}`.
- Each computer computes, for every other linked computer B, its side relative to itself A from the
  mean aim of each computer's screens (unit-vector mean): `dh` = signed heading difference B − A in
  (−180, 180], `de` = eB − eA. If |dh| ≥ |de|: B is **right** when dh > 0, else **left**. Otherwise B
  is **above** when de > 0, else **below**. Both computers must agree (same function).
- No aims for both → the Devices tab asks once: "Where is <name>? ← Left / Right →" (default right),
  synced to the other computer in `ctlHello`. A manual choice overrides aims.
- The shared edge is the outer edge of each computer's whole desktop (bounding box of its screens) on
  that side. Crossing at position p along the controller's edge enters the target at the same
  proportional position along its opposite edge, then clamps into a real screen.
- **Learns when a computer moves (left/right only):** with Roam ready, if the local physical cursor is
  pushed against a left or right outer edge that has **no** neighbour 3 times within 2.5 s (a push =
  cursor at the edge plus ≥ 30 px more motion toward it, separated by moving away ≥ 20 px), and exactly
  one linked computer B currently sits on the opposite side, B moves to this side: store it as the
  pair's `manualSide`, send `ctlHello` (the other computer applies the mirrored side), and show an
  edge pill "PC-INTERN is on this side now · Undo" for 5 s. A new Point setup (`screenLayout` change)
  clears learned/manual sides. Top/bottom edges never learn (the menu bar and taskbar get bumped).
- Switch rules (from Deskflow's Server::isSwitchOkay): no switch within 24 px of a corner (keeps hot
  corners), no switch while a mouse button is held unless a file drag is in progress (§9.5).

### 9.3 Peer messages (both directions, over the peer link)
All coordinates are the **target's** desktop coordinates (points/DIPs, y down — as in `screensInfo`).
```json
{"type":"ctlHello","data":{"v":1,"enabled":true,"platform":"mac|windows",
  "screens":[{"id":"…","x":0,"y":0,"w":1512,"h":982}],"manualSide":null|"left"|"right"|"above"|"below",
  "cmdAsCtrl":true}}
{"type":"ctlEnter","data":{"x":0,"y":420,"clipboard":{"text":"…"}|null}}
{"type":"ctlMove","data":{"x":12.5,"y":431}}                // absolute; coalesced to ≤ 1 per 8 ms
{"type":"ctlButton","data":{"b":"left|right|middle|back|forward","down":true}}
{"type":"ctlWheel","data":{"dx":0,"dy":-120}}               // 120 = one notch; dy > 0 scrolls up/away
{"type":"ctlKey","data":{"usage":4,"down":true}}            // USB HID keyboard-page usage, AFTER mapping
{"type":"ctlLeave","data":{"clipboard":{"text":"…"}|null}}  // controller → target: cursor went home
{"type":"ctlRelease","data":{}}                             // target → controller: local input here
{"type":"ctlDragBegin","data":{"id":"…","count":2,"name":"report.pdf"}}
{"type":"ctlDragCancel","data":{"id":"…"}}
```
- `ctlHello` on every peer-link hello and whenever its fields change. `enabled:false` on either side
  disables Roam for that pair.
- Keys are sent as **physical** keys (HID usage) so the target's own keyboard layout/input language
  applies. On release-to-home the controller sends key-up for every key it still holds down.
- **Modifier mapping** is done by the controller (it knows the target platform). Default `cmdAsCtrl`
  (Mac user typing on the PC): Mac ⌘ → Ctrl, Mac Control → Windows key, Option ↔ Alt; PC → Mac is the
  inverse (Ctrl → ⌘, Win → Control, Alt → Option). Off = plain (⌘ ↔ Win, Control ↔ Ctrl).
- Media keys (volume, play/pause, next/previous, mute, brightness where possible) map to the target's.
- Order is preserved (one TCP connection; `TCP_NODELAY` on peer sockets). Never coalesce keys/buttons.
- Settled details (both apps):
  - `manualSide` is the sender's view ("where the other computer is, from me"); the receiver mirrors it.
    If both set different sides before linking, the lower peer id (UTF-8 bytes) wins.
  - `cmdAsCtrl` is one shared setting for the pair; either side changing it sends `ctlHello`.
  - Media keys: mute / volume up / volume down = keyboard usages 0x7F / 0x80 / 0x81; play-pause, next,
    previous, stop = consumer usages encoded as 0x000C00CD / 0x000C00B5 / 0x000C00B6 / 0x000C00B7 in
    `usage`. Brightness is dropped when the target is Windows.
  - `ctlWheel`: dy > 0 scrolls up/away, dx > 0 scrolls right.
  - A target answers `ctlEnter` with `ctlRelease` when Roam is off there or it's busy controlling.
  - A computer that can't capture or inject (e.g. no Accessibility grant) sends `enabled:false`.
  - During a drag ghost the target never injects the left button; the drop is `ctlButton` up, then
    the controller's `flickStart` with `at`.

### 9.4 Clipboard on crossing
- `ctlEnter` and `ctlLeave` carry the sender's clipboard text if it changed since the last crossing
  (≤ 1 MB). The receiver sets it so copy on one computer → paste on the other works instantly, with no
  round-trip through the phone. The normal phone clipboard sync stays as is.

### 9.5 Dragging files across the edge
- Controller side: a drag with file items in progress (Mac: the drag pasteboard has file URLs; Windows:
  an invisible OLE drop-target window under the cursor at the edge, as Deskflow does) crosses the
  edge → the controller parks its own drag on an invisible **drop catcher** window of H.I.B at the
  park point (so the local drop lands nowhere else) and sends `ctlDragBegin`.
- Target side: shows a small ghost card ("report.pdf" / "2 files") following the cursor.
- Button up on the target → the controller sends the files with the existing file transfer
  (`flickStart` + §6.9, `relayFrom` = controller) plus `"at":{"x":…,"y":…}` = the drop point. The
  target turns the ghost into the usual **Flick card at that point** (saved in Downloads; click to
  open, drag the card into any app). Escape or the cursor going home → `ctlDragCancel`.

### 9.5.1 File drag, round 2: never lost, lands where you let go (2026-12-21)
Real use: the file crossed the edge (Mac log: "file drag true → PC-INTERN") but the drop was never sent — the file
was lost. The user wants: drag a file to the border and it appears on the other computer exactly where released;
left on the desktop it stays on the desktop; one card with the right icon while dragging.
- **Never lost.** Every crossing with a file drag ends in exactly one of: delivered (a notification on both sides says
  where it landed), cancelled by the user (Esc, or dragged back home — "Not sent"), or failed (a notification with
  the reason and a **Try again** button; the source file is never moved or deleted — it's always a copy). Each step is
  logged: `drag begin <n files>`, `drag drop at x,y`, `drag sent`, `drag landed <where>`, `drag cancelled <why>`.
  A drop is recognised from the target's button-up even if the controller's local drag session already ended (the
  controller keeps the file list for the whole session; the helper's "drop" and a plain left-button up both count).
- **One card with a real icon.** While dragging, the target shows one card: the file's own icon (the OS icon for
  that type — PDF, TXT, ZIP, folder… — or a small thumbnail for images), the name, and for several files a stack
  with the count ("3 files"). The controller sends `"kind"` per file in `ctlDragBegin`:
  `{"id","count","name","kinds":["pdf","txt"],"size":<bytes total>,"thumb":"<base64 PNG ≤ 64 KB>"|null}` (`kinds` =
  lower-case extensions; `thumb` only for one image). Receivers map the extension to their own OS icon.
- **Lands where you let go** (the target decides from what is under the drop point):
  - The **desktop** → saved to the Desktop folder (name kept; " (2)" if taken), placed at the drop point when the
    OS allows (Windows: `IFolderView::SelectAndPositionItems` on the desktop view; Mac: Finder `desktop position`
    via Apple events — if that permission is refused, it just lands on the Desktop).
  - A **folder window** (Finder window / Explorer window) → saved into the folder that window shows.
  - Anything else (an app window) → saved to Downloads/H.I.B and the usual Flick card appears at the drop point
    (drag it into the app from there).
  - The target sends `{"type":"ctlDragLanded","data":{"id":"…","where":"Desktop"|"<folder name>"|"Downloads"}}` back
    so the controller can say "Sent report.pdf to PC-INTERN · Desktop".
- Both directions (Mac → PC, PC → Mac), several files at once, folders are zipped (as Flick does today).
- **Settled (Windows 1.12.0):**
  - *Which drag a file belongs to:* the controller adds `"drag":"<ctlDragBegin id>"` to each dropped file's `flickStart`
    (next to `at`); a target without it uses the ghost it was showing. `ctlDragLanded` goes once per drop, after every
    file of it is saved (none saved → none sent), with where they actually went (a folder that refuses the file →
    Downloads, and "Downloads" is said).
  - *Under the point (Windows):* WindowFromPoint at the drop pixel → its top-level window: `Progman`/`WorkerW` = the desktop;
    `CabinetWClass` = an Explorer window → its folder from Shell.Application's windows (same HWND); a folder that isn't
    on disk ("This PC") or anything else (H.I.B's own windows included) = Downloads + the Flick card. Decided when the
    file's `flickStart` arrives; a finished file waits at most 2 s for the answer, else Downloads.
  - *Desktop placement:* the desktop folder view's `SelectAndPositionItems` centres the icon on the drop point, retried
    for ~2 s while the view picks the new file up. "Auto arrange" or "Align to grid" may move it; it stays on the Desktop.
  - *Names:* a taken name gets " (2)", " (3)"… on the Desktop and in folders (Downloads keeps its own naming).
  - *The card:* for the Desktop or a folder the Flick card shows the transfer at the point and then goes (toward the
    file); for Downloads it stays as before.
  - *The ghost card:* this PC's icon for the type (shell image list, 48 px; a drawn page with the type's badge when there
    is none), or the `thumb` for one image; several files = a stack with the count on the icon (first file's icon).
    Sub-line: "<size> · Drop to save it here". No `kinds` (older controller) → the name's extension.
  - *Notifications:* controller "Sent report.pdf to Mac · Desktop" (no `ctlDragLanded` within 5 s after the send ended =
    an older computer: "Sent report.pdf to Mac"); failed "Couldn't send … to Mac" + the reason + **Try again** (same
    files, same point; the session is kept until it ends); Esc "report.pdf · Not sent"; going home with the drag
    (it carries on here) or the link dropping only logs. Target: "report.pdf from Mac · on the Desktop" with **Show**.
  - *ctlDragBegin's thumb* is a JPEG ≤ 64 KB (160 px), the same preview Flick sends; receivers decode either.
  - *Logs:* `Roam: drag begin <n> file(s) → <name>`, `drag drop at x,y on <name>`, `drag sent <what> → <name>`,
    `drag landed <where>`, `drag failed <what> → <name>: <why>`, `drag cancelled (esc|home|link lost)`, and on the target
    `drag drop at x,y from <name>`, `drag landed <where> (<n> files from <name>)`.

### 9.6 What the user sees
- **Devices tab:** "Mouse & keyboard" row per linked computer: switch (default on), side (from Point
  setup or the ← / → picker), "⌘ works as Ctrl on the PC" switch. Status: "Move the cursor off the
  right edge to go to PC-INTERN".
- **Edge glow:** when the cursor is within 40 px of the shared edge (and Roam is ready), a thin cyan
  (#20D9FF) glow appears along that edge with a small pill "PC-INTERN →". Fades out when moving away.
- **In use follows the cursor:** the computer the cursor is on reports `desktopActivity inUse:true`
  immediately (the other false), so Flick / Play / Send default to it.
- **Mac permission:** the Mac needs Accessibility (and Input Monitoring for keys). Capture/injection
  run in a small separate helper, `H.I.B Input`, installed to
  `~/Library/Application Support/H.I.B/H.I.B Input.app` and replaced **only when its own version
  changes**, so the permission survives every H.I.B update (H.I.B itself is re-signed ad hoc on each
  install, which would void the grant). The main app talks to it over a 0600 Unix socket in that
  folder. Settings shows "Allow H.I.B Input" with a button that opens the right Privacy pane, and a
  live tick once granted.
- **Windows:** works without admin; without the guard (§23) it can't drive elevated (admin) windows or the lock screen — say
  so in one line in the Devices row's info.

## 10. Room: arrange your desk

Every app that is part of the space (the phone and each computer) appears in one **Room** view, with
each computer's real displays drawn to their physical shape and size — a 49" Odyssey OLED G9 is a long
32:9 bar, a MacBook is a laptop. The user drags computers into place (left, right, above, below,
offset) and that arrangement is what Roam's cursor follows, edge segment by edge segment.

### 10.1 Richer screen info
`screensInfo` (§7.2) and `ctlHello.screens` (§9.3) items gain:
`"name":"Odyssey OLED G9"` (friendly monitor name — Mac: `NSScreen.localizedName`; Windows:
`QueryDisplayConfig` target `monitorFriendlyDeviceName`), `"mmW":1196,"mmH":337` (physical size; Mac:
`CGDisplayScreenSize`; Windows: EDID from the monitor's registry key; 0 = unknown), `"builtIn":true|false`,
`"pxW":5120,"pxH":1440` (native pixels), `"scale":1.0`. Unknown mm → assume 0.25 mm per point/DIP.
**A computer's screens among themselves** (2026-12-24, `localRects` / `LocalMm`, the same on every computer): what touches in the OS arrangement (within 2 points) touches in the room, each
screen at its own size. From the primary outwards, the longest shared edge first; edges within 24 points of each other stay in line (lower or left first, then upper or right), else the middle of the shared
part does. What touches nothing keeps desktop origin × the primary's mm per point (before this, everything did: a point of a MacBook is smaller than one of a monitor, so the monitor stood 15 cm over the MacBook
and there was no way from one to the other).

### 10.2 Room coordinates and `roomLayout` (peer link, both ways)
- Room space is millimetres, x right, y down. Each computer is one **group**: its screens keep the OS
  arrangement among themselves (positions = OS desktop coordinates × that computer's primary screen
  mm-per-DIP; sizes = each screen's own mm). Groups are placed by an offset (gx, gy).
```json
{"type":"roomLayout","data":{"v":1,"rev":1763712000000,"by":"<computer id>",
  "groups":[{"computer":"<desktop name>","x":0,"y":0},{"computer":"PC-INTERN","x":1210,"y":-40}]}}
```
- Sent on every peer hello and whenever the user moves something. Highest `rev` (ms timestamp) wins;
  equal `rev` → lower `by` (UTF-8 bytes) wins. Both computers store and render the same room.
- **No layout yet** → auto-place with `rev:0` (any edit wins): left → right / above / below from the
  §9.2 side function (Point setup aims or manualSide), else the Mac first and others to its right;
  bottoms aligned (screens sit on one desk line).
- **Learning** (§9.2 dead-edge pushes) now moves the other computer's group so it touches the pushed
  edge (centred on it) and bumps `rev`.

### 10.3 Portals (how Roam uses the room)
- For screens a (computer A) and b (computer B ≠ A): a **portal** exists where a's edge and b's
  opposite edge are within 30 mm of each other and overlap along the edge (right↔left, left↔right,
  bottom↔top, top↔bottom). Crossing a's edge at room position p (mm along the edge) enters b at the same
  p, clamped into the overlap, then converted to b's desktop coordinates. Corners: § 9.2 rule.
- With a room layout, portals replace the §9.2 whole-desktop edges: 3 or 4 computers, above/below and
  partial overlaps all work. Without one, §9.2 stays as is.
- Settled details (both apps, so both compute identical portals):
  - A group's offset (x, y) is the room position of that computer's desktop origin (0, 0). The primary
    screen is the one whose origin is (0, 0), else the first listed; mm per point/DIP = its `mmW` / its
    width (0.25 when unknown); each other screen sits at its OS position × that factor, at its own size.
  - Points convert desktop ↔ room linearly inside each screen's own two rectangles.
  - The cursor crosses only inside a portal's overlap (the clamp only guards the ends) and enters 1
    point/DIP inside the other screen's edge. Several portals at one point: the smallest |gap|, then the
    longest overlap, then the lower computer id (UTF-8 bytes), then the lower screen index.
  - Offsets and mm are whole numbers on the wire (rounded half away from zero). An edit's
    `rev` = max(now ms, current rev + 1).
  - The same author's same-`rev` layout with other groups replaces the older one (an auto layout re-sent
    after another computer joined); a computer never adopts an older copy of its own layout.
  - Portals are used only with computers that sent `roomLayout` on the current link; with others, §9.2.
  - With nothing stored, each computer stands by its own auto layout (rev 0) and sends it; computers the
    stored layout doesn't place are auto-placed around this computer (left/right on its desk line,
    above/below centred on it). Nothing known at all: the Mac first, the others to its right, bottoms on
    y = 0.
  - Implausible sizes are sent as 0 at the source: each axis must be 0.05–1.5 mm per point/DIP and the two
    within 1.5× of each other (an aspect-only EDID, a TV claiming metres → 0).
  - Learning puts the other group touching this computer's whole group on the pushed side, centred.

### 10.4 Room view (Mac and Windows; same look)
- Opens from the Devices tab ("Arrange") and **by itself the first time a new computer joins** ("Arrange
  your desk"). Title "Your desk", subtitle "Drag your computers to where they really are".
- A front view of the desk: a soft desk line at the bottom; each display a rounded rectangle at true
  proportions (glass panel, cyan edge when hovered, the display's name and resolution inside, e.g.
  "Odyssey OLED G9 · 5120×1440"); a MacBook drawn as a laptop (screen + thin base); external monitors
  with a small stand. Each computer's screens move together; a label under each group with the
  computer's name and a "This Mac" / "This PC" badge.
- Phones/tablets in the space appear as small device chips at the side (with battery), not draggable.
- Dragging snaps a group's edges to another group's edges within 40 mm and shows the touching segment
  as a glowing cyan line (that's where the mouse will cross). A group touching nothing shows "Not
  connected to anything" in amber. Esc / Cancel restores; changes apply live (send `roomLayout`).
- Scales to fit; works with 2, 3 or 4 computers.

## 11. Point to act

Whatever the phone points at receives what the phone does — not only Flick.

### 11.1 Phone
- One shared **point target** used by: Desk Deck, the Remote (keys/arrows/text), Scenes, the computer
  media controls, and the Play on… default. While any of those screens is open, aim tracking runs;
  target = the computer owning the aimed screen (nearest within 35°, §7.6), else the target rule.
- Those screens show a chip "→ <computer>" that updates live (light haptic tick on change), and the
  phone sends `flickAim{screen, label}` so the pointed screen glows with that screen's label.
- Every action from them goes to the target computer only. Desk Deck: when the target changes, send
  `deckOpen{open:false}` to the old computer and `deckOpen{open:true}` to the new one; the deck shows
  the target's live state (CPU, memory, battery, network…).

### 11.2 `flickAim.label`
- `flickAim` gains optional `"label":"Desk Deck"` (phone-provided, short). The aim-light pill shows it
  instead of "Flick lands here" (which stays the default when absent).

### 11.3 Windows gains the actions it lacked (match the Mac's payloads exactly)
- `deckOpen` / `deckState` / `deckAction` / `deckActionResult` (Mac: Core/DeskDeck/DeskDeckManager.swift):
  lock, screensaver, play_pause, next, previous, vol_up, vol_down, mute, screenshot, phone_audio,
  mic_mute, mission_control (→ Task View), show_desktop, open_app; brightness where the display allows
  it; anything unsupported answers `deckActionResult{ok:false,error:"Not available on Windows"}`.
- `remoteControl` (Mac: WebSocketServer+Handlers.swift, MacRemoteManager) — keys, arrows, text → SendInput.
- `macMediaControl` (play/pause, next, previous, volume) → media keys / system volume.
- Windows details (settled): `deckState` carries the Mac's fields except `nextEvent` (no calendar);
  `memPressure` is "warning" from 85 % memory in use and "critical" from 95 %; `screenshot` = Win+PrintScreen
  (saved like ⌘⇧3); `screensaver` starts the screensaver when one is set, else turns the displays off;
  `mic_mute` toggles the default microphone's mute (console and communications); `brightness_*` steps DDC/CI
  monitors 10 %, else a laptop panel through WMI, else `ok:false` "This PC's display doesn't allow brightness
  control"; `vol_*` are the volume keys (Windows' own flyout) and `macVolume` follows 0.5 s later like the
  Mac; in `remoteControl` the phone's `cmd`/`command` and `ctrl`/`control` modifiers (and the ⌘/Control
  keycodes) are Ctrl, `option`/`alt` is Alt; macOS keycodes are translated to physical keys, so the PC's own
  layout applies; `macMediaControl` play/pause/playPause all toggle (Windows has one play/pause key) and
  answer `macMediaControlResponse`.

## 12. Roam, round 2 (what real use showed)

### 12.1 The cursor must be visible on a computer with no mouse of its own (Windows)
Windows hides the pointer when no mouse is attached (`GetSystemMetrics(SM_MOUSEPRESENT) == 0`), so a PC driven
from the Mac showed no cursor. While a Windows computer is **controlled** and has no mouse, turn on Mouse Keys
(`SPI_SETMOUSEKEYS` with `MKF_AVAILABLE | MKF_MOUSEKEYSON | MKF_REPLACENUMBERS`, as Deskflow's
MSWindowsComputer does) and restore the user's previous Mouse Keys setting on release, on exit and — if H.I.B
crashed while it was on — at the next start. Re-check `SM_MOUSEPRESENT` on `WM_DEVICECHANGE`.

### 12.2 Keys must reach the target, or say why
- Target (Windows): before injecting, check the foreground window's process. If it is elevated (admin) and
  H.I.B isn't, Windows (UIPI) silently drops our input: show the pill "The app in front runs as administrator
  — H.I.B can't type into it" once per app, and log it. `SendInput` returning 0 → log `GetLastError()`.
- Both sides log the key path without contents: per 10 s, counts of keys captured / sent / received / injected /
  unmapped, plus every unmapped key code. Never log characters.
- **Get a computer's log from the Mac:** the Devices row for a linked PC gets "Get log" (also in the menu-bar
  menu ▸ Diagnostics): send `peerDiag` (§3.3) over the existing peer link, save `peerDiagLog.text` to
  `~/Library/Logs/H.I.B/<computer name>.log` and reveal it in Finder. Windows offers the same for the Mac
  (the Mac answers `peerDiag` with the tail of its own log, `~/Library/Logs/H.I.B/H.I.B.log`, scrubbed — the Mac
  app writes that rolling log, ≤ 2 MB, Roam/peer/ADB lines only).

### 12.3 Smoother
- Controller: send `ctlMove` immediately when nothing is in flight; while a frame is still being written, keep
  only the newest position and send it the moment the socket is free. No fixed 8 ms timer.
- Target: apply input on a dedicated high-priority input thread — never the UI thread, never through a
  dispatcher queue, no per-move logging or allocation.
- Both: `TCP_NODELAY` (have), WebSocket compression off for the peer link, frames small.
- Show the live link latency (peer ping RTT, median of the last 20) in the Devices row: "Latency 3 ms". Above
  25 ms show the tip "Wi-Fi is adding delay — 5 GHz or a cable to one computer helps".
- Scrolling: accumulate fractional wheel deltas and send them as they come (Windows accepts sub-notch deltas;
  the Mac posts pixel scroll events), so trackpad scrolling is smooth, not stepped.

### 12.4 Games and full-screen apps (game mode)
The controller keeps a virtual cursor for the target; a game that locks the real cursor at the centre let that
virtual cursor drift to the edge and the mouse fell back to the Mac mid-game.
- Each computer watches its own foreground app and reports its state to every linked computer:
  `{"type":"ctlTargetState","data":{"mode":"normal|fullscreen|locked","app":"VALORANT-Win64-Shipping.exe"}}`
  (on change). Windows: `fullscreen` = the foreground window covers its whole monitor; `locked` = fullscreen
  and the cursor is hidden (`GetCursorInfo` flags 0) or clipped (`GetClipCursor` smaller than that monitor).
  Mac: `fullscreen` = the frontmost app has a full-screen window on that display; `locked` = also the cursor is
  hidden/disassociated. Exclude H.I.B's own windows.
- Controlling a `locked` target: send **relative** moves `{"type":"ctlRel","data":{"dx":3,"dy":-1}}` (the
  target injects them without MOUSEEVENTF_ABSOLUTE so games see raw motion), the virtual cursor is frozen and
  the mouse **never** leaves by an edge. Leave with the lock hotkey (§12.5) or when the game shows its cursor
  again (state goes back to `fullscreen`/`normal`).
- `fullscreen` (on either side, also when the PC is driving itself while a game runs on it): edges are closed
  except the **gate** — the top 15 % (at least 60 px) of each shared edge — and crossing there needs a double
  push (two pushes within 500 ms, Deskflow's switch double-tap). First push shows a small pill at the gate:
  "Game running — push again here to leave".
- A pill on entering game mode on the controlling side: "Game mode · the mouse stays on <name> · ⌃⌥⌘L to leave"
  (Windows keyboard: "Scroll Lock or Ctrl+Alt+Shift+L"). Settings: "Game mode: automatic (default) / off".

### 12.5 Deskflow features we were missing
- **Lock to this computer:** ⌃⌥⌘L on a Mac keyboard; Scroll Lock or Ctrl+Alt+Shift+L on a PC keyboard (hotkeys are
  read on the controller's own keyboard). Toggles; a pill shows "Locked to <name>".
- **Jump hotkeys:** ⌃⌥⌘← / → / ↑ / ↓ (Mac) and Ctrl+Alt+Shift+arrows (PC) jump the cursor to the computer on that
  side (centre of its main screen).
- **Lock together** (default on): locking one computer's screen locks the other linked computers
  (`{"type":"ctlScreenLock","data":{}}`); unlocking does not unlock others.
- **Keep the target awake:** while controlled, the target holds an idle-sleep/display-sleep assertion.
- **Pointer speed per computer** (Devices row slider, 0.5×–2×, default 1×) applied by the controller to deltas
  sent to that target; **scroll speed** and **natural scrolling** per target likewise.
- **Clipboard images** on crossing (PNG ≤ 8 MB) in addition to text (§9.4): `clipboard:{"text":…}` or
  `{"png":"<base64>"}`.
- **Key repeat:** forward the controller's auto-repeat key-downs; the target injects each (Windows doesn't
  auto-repeat injected keys on its own).

### 12.6 Settled (both apps)
- **Gate:** measured on the screen the cursor is on — the top 15 % of a left/right edge, the left-most 15 % of a
  top/bottom edge, at least 60 px, never longer than the edge; a neighbour (portal or §9.2 edge) is still needed there.
- **Double push:** a push = a crossing attempt inside the gate. The second must come ≤ 500 ms after the last event of
  the first, after moving back ≥ 3 px from the edge. Pushes outside the gate never count (they may show the pill).
- **`ctlRel`:** `dx`/`dy` whole counts, screen axes (dy > 0 = down), pointer speed already applied, fractions
  carried by the controller; receivers accept floats. While a frame is in flight relative motion is summed, never
  dropped; absolute `ctlMove` keeps only the newest.
- **`ctlTargetState`:** sent on every peer link-up (even `normal`) and on change; unknown modes read as `normal`.
  Game mode off on a computer = it reports `normal` and ignores the other's state.
- **Game mode exits:** the lock hotkey in game mode sends the cursor home to where it left (with `ctlLeave`). When
  the target goes back from `locked`, the controller puts its virtual cursor at the centre of that screen.
- **`ctlScreenLock`:** sent to linked computers with Roam on for the pair when the sender's "Lock together" is on;
  obeyed only when the receiver's own setting is on and its screen isn't locked yet; a lock caused by
  `ctlScreenLock` doesn't send one back (5 s quiet).
- **Clipboard:** one of `{"text":…}` or `{"png":"<base64>"}`; text wins when the clipboard has both; PNG ≤ 8 000 000
  bytes before base64, else nothing is carried; receivers ignore data that isn't a PNG.
- **Key repeat:** a repeat is just `ctlKey` down again with the same usage (no extra field).
- **Jump:** lands at the centre of the main screen (origin 0,0, else the first listed). With a room, "on that side"
  compares group centres (nearest first); without one, the §9.2 side. The hotkey's own key (L / arrow) never
  reaches the target; modifiers already sent are released as usual.
- **Latency:** each side times its own pings (pings carry no id; each pong matches the oldest outstanding ping).
  The Mac pings each linked Roam computer every 3 s (0.5 s while controlling).
- **Mac log:** `~/Library/Logs/H.I.B/H.I.B.log` keeps console lines starting `[roam`, `[room`, `[peer`, `[space`,
  `[adb…`, `[scrcpy…`, `[diag`, `[hib`, each prefixed `YYYY-MM-DD HH:MM:SS.mmm `; past 2 MB the newest 1 MB stays.
  "Get log" saves to `<name>.log` with `/`, `:` and `\` in the name replaced by `-`.

### 12.7 One cursor on screen (2026-12-21)
What real use showed: while the Mac drove the PC, the PC kept grabbing the cursor back ("used there") a split second
after each crossing, so the cursor bounced between the two screens; and the computer not in use still showed its
own cursor sitting on its screen.
- **Real use only.** A target counts its own mouse motion from where the cursor **really is now** (the injected moves
  put it there), never from where its own mouse last left it. Motion adds up only within **400 ms** and must reach
  **12 px** (Windows; the Mac helper keeps its own rule). A click, a wheel turn or a key is always real use.
- **The computer not in use hides its cursor.** When the controller sends `ctlLeave` (it took the cursor home), the
  target hides its pointer where it is until its **own** mouse moves it (or a click, or it is driven again).
  Windows: the 1×1 hider window slides under the cursor (no `SetCursorPos`); Mac: `CGDisplayHideCursor` from H.I.B
  with `SetsCursorInBackground`, shown again by the mouse watcher. Never hidden while that computer's mouse watcher
  is off.

### 12.8 Your own shortcuts (2026-12-21)
Every H.I.B shortcut can be changed, on each computer for its own keyboard (not synced; each keyboard is different).
- **Which:** Lock to this computer (§12.5), Jump left / right / up / down (§12.5), Switch the monitor (§18.3).
  Defaults stay as today (Mac ⌃⌥⌘L, ⌃⌥⌘←→↑↓, ⌃⌥⌘M; PC Ctrl+Alt+Shift+L or Scroll Lock, Ctrl+Alt+Shift+arrows,
  Ctrl+Alt+Shift+M). On the PC, Scroll Lock stays an extra way to lock unless the Lock shortcut is changed.
- **Where:** Settings ▸ Mouse & keyboard ▸ "Shortcuts": one row per action with the current shortcut as key caps,
  "Change" (record: "Press the new shortcut… Esc to cancel"), and "Reset". "Reset all" at the bottom.
- **Rules:** a shortcut needs at least one modifier (⌃ ⌥ ⌘ ⇧ / Ctrl Alt Shift Win) plus one ordinary key, or a lone
  F13–F24 / Scroll Lock / Pause. Two H.I.B actions can't share one ("Already used for Lock"). The Mac says "Another
  app already uses this" when the system refuses to register it, and keeps the old one.
- **Everywhere it works today:** the same shortcut is read while the cursor is here and, on the controller's keyboard,
  while it is on the other computer (the key that fires it never reaches the other computer).
- Stored per computer: Mac `UserDefaults` (`hib.shortcuts`), Windows `roam.json`. Logged once when changed
  (`[roam] shortcut <action>: <keys>` / `Roam: shortcut …`).
- **Settled (Windows 1.11.0):**
  - *Matching:* the modifiers held must be exactly the shortcut's (left and right count the same; Ctrl+Alt+Shift+K is not
    Ctrl+Alt+K). A lone key (F13–F24 / Scroll Lock / Pause) also fires with other modifiers held, unless that exact
    combination is another shortcut. The extra Scroll Lock comes back when Lock is reset or set to its default again.
  - *Rules:* a modifier key alone → "Add one more key"; an ordinary key with no modifier → "Add Ctrl, Alt, Shift or Win — or
    use F13–F24, Scroll Lock or Pause". While Lock is unchanged, lone Scroll Lock is "Already used for Lock". Esc alone cancels
    recording; Ctrl+Esc (etc.) can be a shortcut. A refused shortcut shows why under the action and recording goes on.
  - *Recording:* the H.I.B window reads the keys; the hotkey hook fires nothing and eats nothing meanwhile (a key it already
    ate still has its release eaten). Leaving the page, the window losing focus or "Cancel" keeps the old shortcut. While
    the modifiers are held the row shows them ("Ctrl" "Alt" "…").
  - *Win / Alt:* when a shortcut with Win or Alt fires, the hook taps an unassigned key (VK 0xE8, marked as ours) so letting go
    of Win/Alt doesn't open Start or the menu bar.
  - *roam.json:* `"Shortcuts": {"lock": "Ctrl+Alt+K"}` — only the changed ones, as key-cap text; a key with no name is
    `Key 0xNN`. Read as a whole (a swap survives); an unreadable, invalid or clashing entry keeps its default.
  - *Texts:* the game-mode / lock pills and statuses say the Lock shortcut ("Scroll Lock or Ctrl+Alt+Shift+L" by default),
    the Devices monitor row and the "monitor shows this PC" status say Switch the monitor's, and Settings sums all of them
    up under the rows ("… arrows" while the four jumps share their modifiers on the arrows, else each one).

## 13. ADB that stays connected (Mac and Windows)
Whenever the phone link is up and this computer has ever had ADB working with this phone (or the phone's
`adbSetupState` says Wireless debugging is on), keep ADB connected without any button:
- try at link-up, whenever `adbSetupState.connectPort` changes, right after a network change, and every 10 s
  while disconnected (backoff to 60 s; reset on any of the triggers);
- use the phone's reported `connectPort` first, then remembered ports;
- if connecting fails with "No route to host" / refused while the phone answers on the app link, restart the
  adb server **from H.I.B** once (so it runs under H.I.B's own Local Network permission on macOS), then retry;
- show the state quietly ("ADB · connected" / "reconnecting…") and never toast on retries. The
  "Connect ADB" button stays as a manual nudge only.

## 14. Flick bundles (many at once)
- The phone throws every selected item in **one** throw. Each `flickStart` carries
  `"bundle":{"id":"…","index":0,"count":5}` (same `id`, `screen`, `at`, `exitXRatio`, `velocity` for all).
- **Computer:** a bundle lands as one stacked card (the first item on top, the next 2–3 peeking out with small
  rotations, a count badge "5"), with the usual landing spring. Click the stack → it **fans out** into a pattern
  centred on where it landed, with staggered springs:
  2 = side by side · 3 = two on top, one centred below · 4 = 2×2 · 5 = dice-five (2 top, 1 middle, 2 bottom) ·
  6 = 3×2 · 7 = 2-3-2 · 8 = 3-2-3 · 9 = 3×3 · 10+ = a grid with a "+N" card that opens the folder.
  Fanned cards work like single cards (click opens, drag out). A small "Gather" control (or Esc, or clicking
  empty space) stacks them again; dragging the **stack** drags all files at once.
- **Layout details (Windows, for the Mac to match):** one unit = a card plus a 22 pt gap; dice-five nests the middle
  card half a row between the corners; 10+ is the 3×3 grid where the 9th place is "+N" (N = count − 8); the fan
  moves to stay on screen and shrinks (never below 45 %) when it can't fit; a soft ink/cyan halo behind the cards is
  the "empty space" that gathers on click; the Gather pill also offers Show in folder.
- Files of a bundle are saved together under Downloads (as today) and the card shows progress for the whole
  bundle until all arrived.
- **Computer → phone:** a bundle arrives as one notification "5 photos from <name>" with a preview strip; tapping
  opens a viewer with all of them (Open / Share / Save all).

## 15. Phone Remote: see, drive and unlock (phase 1)
Design and reasons: `docs/superpowers/specs/2026-11-24-phone-remote-design.md`. This section is the contract.

### 15.1 Main link (`/socket`, encrypted as today)
```json
P→D {"type":"remoteHelloRequest","data":{}}
D→P {"type":"remoteHello","data":{"v":1,"id":"<computer id, §2>","platform":"mac|windows",
      "screen":true,"control":true,"unlock":"ready|needsSetup|unsupported|managed","locked":false,
      "displays":[{"id":"<§7.1 id>","name":"Odyssey G9","w":5120,"h":1440,"main":true}],
      "addrs":["100.101.102.103","fd7a:115c:a1e0::1"]}}
D→P {"type":"remoteLockState","data":{"locked":true}}           // on change, to every connected phone
D→P {"type":"remoteFocus","data":{"text":true,"secure":false}}   // on change (debounce 150 ms) while a /screen session is open
P→D {"type":"unlockRequest","data":{}}
D→P {"type":"unlockChallenge","data":{"nonce":"<base64, 32 random bytes>"}}   // valid 30 s, one use
P→D {"type":"unlockApprove","data":{"nonce":"…","sig":"<base64 DER ECDSA P-256/SHA-256>"}}
D→P {"type":"unlockResult","data":{"ok":false,"error":null|"notSetUp|wrongPassword|notLocked|failed|expired|badSignature|busy"}}
D→P {"type":"unlockEnrollRequest","data":{"name":"<computer name>"}}  // computer's setup asks the phone for its key
P→D {"type":"unlockEnroll","data":{"phoneId":"<stable random id of this phone install>","publicKey":"<base64 X.509 SPKI DER, P-256>"}}
D→P {"type":"unlockEnrollResult","data":{"ok":true}}
```
- `remoteHello` is sent on request and whenever any field changes. `control:false` / `screen:false` when the
  user turned "Allow viewing and control" off. `addrs` = this computer's Tailscale addresses: interface
  addresses inside `100.64.0.0/10` or `fd7a:115c:a1e0::/48` (empty if none). The phone remembers them per
  computer id and dials them when LAN addresses fail (start them 1 s after the LAN attempts; first open wins).
- **Signature:** `sig` = ECDSA-SHA256 (DER) over the UTF-8 bytes of `"hib-unlock-v1|" + id + "|" + nonce`
  (`id` = `remoteHello.id`, `nonce` = the base64 string exactly as sent). Android signs through
  `BiometricPrompt.CryptoObject(Signature("SHA256withECDSA"))` with a Keystore key created with
  `setUserAuthenticationRequired(true)` + auth-per-use (`BIOMETRIC_STRONG | DEVICE_CREDENTIAL`),
  `setInvalidatedByBiometricEnrollment(true)`, StrongBox if available; one key per computer id.
- **Enrolment:** accepted only while the computer's own "Set up Unlock from phone" flow is open (≤ 2 min after it
  sent `unlockEnrollRequest`), from the phone link it sent the request on. One enrolled key per computer
  (re-enrolling replaces it). The phone shows "Allow unlocking <name> with your fingerprint?" then the prompt.
- **Rate limits:** one `unlockRequest` per 5 s (else `busy`); after 3 `wrongPassword` results, unlock turns off on
  that computer (`unlock:"needsSetup"`) until set up again there.
- Windows in phase 1 reports `unlock:"managed"` when domain- or Entra-joined, else `"unsupported"`.

### 15.2 Input
Unchanged `remoteControl` (PROTOCOL.md): `mouse_move{dx,dy}`, `mouse_click{button,isDown}`, `mouse_scroll{dx,dy}`,
`keypress{keycode,modifiers}`, `type{text}`. Drag = `mouse_click left isDown:true`, moves, `isDown:false`.
On the Mac these are executed by the `H.I.B Input` helper (so they survive app updates).

### 15.3 Screen stream (`ws://<ip>:<port>/screen`)
- Opened by the phone only while the Remote picture is visible; one session per phone per computer.
- **Text frames** are encrypted exactly like `/socket` (base64 of `nonce12‖ct‖tag16`, pairing key).
  **Binary frames** are the same AES-256-GCM output **raw** (no base64): `nonce12‖ct‖tag16`.
- The first frame must be a text `screenOpen` that decrypts with the pairing key within 5 s, else close 4003.
```json
P→D {"type":"screenOpen","data":{"display":"<id or \"\" = main>","maxW":2400,"maxH":1080,"fps":60,
      "codec":"h264|jpeg","view":{"x":0,"y":0,"w":1,"h":1}}}
D→P {"type":"screenOpened","data":{"display":"<id>","w":1920,"h":540,"codec":"h264"}}   // w,h = encoded size
P→D {"type":"screenView","data":{"x":0.2,"y":0.1,"w":0.5,"h":0.5}}   // visible region, fractions of the display
P→D {"type":"screenDisplay","data":{"display":"<id>"}}                // → new screenOpened + keyframe
P→D {"type":"screenKeyframe","data":{}}
P→D {"type":"screenPing","data":{"t":<phone ms>}}  → D→P {"type":"screenPong","data":{"t":<same>}}  // every 1 s
P→D {"type":"screenStats","data":{"fps":58,"rttMs":23,"decodeMs":4}}  // every 2 s
D→P {"type":"screenPaused","data":{"reason":"locked|macPermission|stopped"}}
D→P {"type":"screenResumed","data":{}}                                // followed by config + keyframe
```
- **Binary plaintext** = 22-byte little-endian header, then payload:
  `u8 kind` (1 = config: H.264 SPS+PPS Annex-B, 2 = keyframe, 3 = frame, 4 = JPEG image) ·
  `u32 seq` · `u64 ptsMicros` · `f32 cursorX` · `f32 cursorY` (fractions of the **encoded view**, may be outside
  0…1 when the cursor is off the view) · `u8 cursorVisible` (0/1).
  H.264 payloads are Annex-B access units (start codes), Baseline/Main, no B-frames; a config frame (kind 1)
  precedes **every** keyframe (so a phone that reset its decoder after `screenKeyframe` recovers). Keyframe every 2 s and on `screenKeyframe`.
- **Cursor:** never drawn into the video; the phone draws it from the header.
- **Adaptive:** start 8 Mbps / 60 fps on a LAN route, 3 Mbps / 30 fps when the phone is on a Tailscale address
  (it says so with `"route":"tailscale"` in `screenOpen`). The server never queues more than 2 frames: when the
  socket is behind, it drops non-key frames (newest wins) and steps the bitrate down (×0.7, floor 1 Mbps), then
  fps (60 → 30 → 15); it steps back up after 5 s without drops.
- **Close codes:** 4003 bad key · 4010 screen capture not permitted (Mac: Screen Recording for H.I.B Input) ·
  4012 viewing turned off or Stop pressed (refused for 60 s after Stop) · 4013 another phone already viewing.
- **Locked:** no video while locked; `screenPaused{reason:"locked"}`, then `screenResumed` after unlock.
- **JPEG fallback** (`codec:"jpeg"`, when the phone's decoder can't do H.264): kind 4, ≤ 10 fps, quality 0.6.

### 15.4 On the computer
- While any `/screen` session is open: pill "● Controlled from <phone name>" with **Stop** (top-centre of the main
  display, click-through except the button), and a keep-awake assertion (display + system).
- "Stay reachable when locked" (default on once unlock is set up): prevent idle **system** sleep while on mains
  power (display may sleep).
- Settings (same words on both): **Phone remote** — Allow viewing and control · Unlock from phone (Set up / Change
  password / Turn off; Windows: explains managed / not yet) · Stay reachable when locked · (Mac) Screen
  Recording for H.I.B Input with live tick and Open button.
- Log: `[remote] opened by <phone> display <name> <w>x<h> <codec>`, `[remote] closed (<reason>)`,
  `[remote] unlock ok|failed <error>` — never the password.

## 16. Clipboard that just works (all three apps)
Root causes found 2026-11-25: phone copies only synced while H.I.B was on screen (Android denies background
reads: logcat "Denying clipboard access to com.sameerasw.airsync"); late/stale clips overwrote newer ones (no
ordering); one copy echoed several times (Roam-applied and BLE-applied clips skipped the sync dedupe; the Mac sent
every clip over WebSocket **and** BLE); Windows lost copies made around a reconnect, never re-sent text it once
received, and dropped a copy for good when a clipboard read failed; nothing was re-sent to a computer whose link was
coming back.

### 16.1 Every clip has an identity
`clipboardUpdate` (phone link, both directions), the Roam `clipboard` object (§9.4/§12.6) and BLE clips gain:
```json
{"text":"…" | "png":"<base64>", "id":"<16 random bytes, base64url>", "ts":1764072000123, "origin":"<device id>"}
```
- `ts` = the origin's wall-clock ms when the user copied (when its watcher first saw the change). `origin` = §2 id
  (`"phone"` for the phone). Relays (the phone) forward `id`, `ts`, `origin` **unchanged** and never send a clip back
  to its `origin` or to the link it came from.
- Missing fields (older versions): `id` = sha256 of the content (base64url, first 16 bytes), `ts` = receive time,
  `origin` = the sending link's device.

### 16.2 Rules on every device
- **Seen ids:** keep the last 64 ids applied or sent. A clip whose id was seen is ignored (kills echo loops).
- **Newest wins:** keep `localTs` = ts of what is on this device's clipboard now (its own copy time, or the applied
  clip's `ts`). Apply an incoming clip only if `ts > localTs - 1500` (1.5 s clock-skew allowance) — a late, older
  clip never overwrites a newer copy.
- **Applying is not copying:** after applying, the device records the applied content's sha256 and change marker
  (Mac `changeCount`, Windows sequence number, Android the clip description timestamp); its watcher must not send
  that change out again. Every path that writes the clipboard (phone link, Roam crossing, BLE, Flick text copy) goes
  through the one sync component so this always holds.
- **Copying the same text again is a new clip:** a user change to the clipboard always gets a new id, even if the
  text equals an earlier one.
- **Catch-up on link-up:** when a link becomes ready (phone↔computer, either side), each side sends its current clip
  (with its original `id`/`ts`/`origin`) if it is a real clip (not empty) and younger than 10 minutes; the other side
  decides with the rules above. No silent "baseline" that swallows a copy.
- **Reads that fail are retried:** if reading the clipboard fails (Windows OpenClipboard contention, busy UI thread),
  retry 5× over ~1 s without marking the change as handled.
- **One transport per clip:** the Mac sends over BLE only when the WebSocket link is down.
- **Limits:** text ≤ 1 MB; PNG ≤ 8 000 000 bytes before base64; larger → not carried (log one line).
- **Settings:** "Clipboard sync" off on a device means it neither sends nor applies (both directions, all paths
  except an explicit user action such as "Send clipboard").

### 16.3 Phone: copies made while H.I.B is in the background
- Detection: H.I.B reads its own "Denying clipboard access to com.sameerasw.airsync" log line (needs `READ_LOGS`,
  granted over ADB by the computer's existing app-ops granter: `pm grant com.sameerasw.airsync
  android.permission.READ_LOGS` and `appops set com.sameerasw.airsync SYSTEM_ALERT_WINDOW allow`). On that line (or
  on a `OnPrimaryClipChangedListener` callback that can't read), it briefly takes input focus with a 1×1 focusable
  overlay window, reads the clip, sends it, removes the overlay (≤ 300 ms, invisible).
- When `READ_LOGS` isn't granted yet: reading happens whenever H.I.B comes to the front, from the notification's
  "Send clipboard" action, the Quick Settings tile and the share sheet; Settings → Clipboard shows "Copies made in
  other apps sync once ADB has set this up" with the state.
- Android 13+ may ask "Allow H.I.B to access all device logs?" — the setup text tells the user to choose Allow.
- Image copies on the phone (clip with an image `content://` URI) are sent as `png` (re-encoded, ≤ 8 MB).

### 16.4 Diagnostics
Each app logs one line per clip event: `[clip] copied|sent|applied|ignored(seen|older|off|size) id=<first 6 chars>
from=<origin> via=<phone|roam|ble>` — never the content.

### 16.5 Computers watch for phone copies too (2026-12-16)
Why: the phone's own log watcher (§16.3) may only start while H.I.B is on screen (Android 13+ log-access
prompt). After H.I.B on the phone restarts or updates in the background, phone copies stopped syncing until the
user opened H.I.B. A computer's ADB shell reads the phone's log with no prompt.

- While a computer has ADB connected to the phone (the ADB keeper, §13), it runs
  `adb -s <serial> logcat -v brief -T 1 ClipboardService:V *:S` and restarts it (after 2 s, then backing off to
  30 s) if it exits while ADB is still connected. It stops when ADB disconnects.
- On a line containing `Denying clipboard access to com.sameerasw.airsync` (case-sensitive), it sends
  `{"type":"clipPoke","data":{}}` to the phone over the phone link, at most once per 700 ms. Lines in the first
  750 ms after the reader starts are the old log's tail: ignore them.
- The phone treats `clipPoke` exactly like its own denial line: one focus read (1×1 overlay), sharing the same
  700 ms gap, so two computers and the phone's own watcher never cause more than one read per copy. A read that
  finds a clip already seen sends nothing (§16.2).
- Log `[clip] poke from adb` on the computer once per minute at most (not per line).

## 17. A phone link that lets the phone sleep (2026-12-16)
Why: every computer pinged the phone every 4.5 s, around the clock. Each ping wakes the phone's CPU and Wi-Fi;
with two computers the phone could barely sleep (battery data: awake 61% of screen-off time).

- **Phone → computer:** `{"type":"phonePower","data":{"idle":true|false}}` on every computer link.
  - `idle:true` once the screen has been off for 30 s; `idle:false` at once when the screen turns on after an
    `idle:true` (a screen that was off for less than 30 s changes nothing).
  - Also sent right after each link's handshake with the current state.
- **Computer, while that phone link is idle:** ping the phone every **60 s** (instead of 4.5 s) and drop the
  link only after **150 s** with no frame from the phone (instead of the awake timeout).
- **Computer, while idle, says nothing by itself** (2026-12-23; his phone lost 13 % in three hours lying still, and every
  message wakes it). What a *person* does goes out at once, asleep or not: a clip, a file, a flick, ring, a camera request,
  a call's answer, a reply, an answer to something the phone asked. What the computer says *by itself* waits:
  `desktopActivity` (no heartbeat either), `status`, the album picture, `look`, `screensInfo`, `remoteLockState`,
  `remoteHello` after a change, and `deckState` if the deck was left open.
  - Only the **newest** of each type is kept, and it goes out once, the moment the phone says `idle:false`, as things are
    *then* (not as they were). `deckState` isn't kept: the next one follows within 2 s.
  - A link that goes away takes what waited with it; a new link starts awake and tells everything as usual.
  - Other computers are not affected: `peerActivity` and `peerLook` go on.
- **Computer, awake:** `status` at most every **3 s**, always the newest; the album picture only when it changed (the
  phone keeps the one it has when `albumArt` is missing or null). H.I.B for Windows sends no `status`.
- **adb while idle:** no connection check, no reconnect attempt, no `refreshAdbPorts`, and the clipboard log reader (§16.5)
  is stopped. All of it looks again at once on `idle:false`. A press (Connect, its screen) works at any time.
- **adb's own keep-alive:** adb's server sends a wirelessly connected phone a TCP keep-alive **every second** unless
  `ADB_TCP_KEEPALIVE_INTERVAL` (seconds) says otherwise. Start every adb and scrcpy with it at **60**; it counts for the
  process that starts the server, so a server that already runs keeps its own.
- **Broadcasts** reach a sleeping phone too (it holds a multicast lock): while its link is idle the periodic peer beacon
  (§3.3.1) goes out every **5 minutes**, not 10 s, and a built-in mDNS responder makes no announcements by itself. Bursts
  (start, network change, wake), answers and replies stay.
- **Calling for a device that isn't there** (presence to an unlinked phone, and the peer beacon): every **10 s** for the first 3 minutes,
  every **minute** until a quarter of an hour, then every **5 minutes**. The quick pace starts over when the device just left, on another
  network, when this computer wakes up, when someone opens H.I.B's window, and when a phone is heard that was silent for 10 minutes. The
  direct attempts to reach a known computer slow down the same way (5 s … 60 s … 5 minutes).
- **A computer nobody has seen for 21 days** gets nothing: no beacon, no attempts. Its own beacon, or the phone naming it, brings it back.
- **The measure:** a linked phone that sleeps while nothing happens gets about 60 pings an hour and nothing else, and no adb
  command runs. Calling for one that is away: about 40 times in the first hour and 12 in each hour after that (it was 360).
- **Computer, on `idle:false`, on a new link, or if it never got `phonePower`:** the awake behaviour (4.5 s pings,
  its usual timeout). A computer that doesn't know `phonePower` ignores it, which is safe.
- **Phone:** its own WebSocket-level ping (OkHttp) goes from 5 s to **30 s** on every link; computers' pings and
  any message still prove the link is alive.
- Computers log `[phone] idle: pings every 60 s` / `[phone] awake: pings every 4.5 s` when it changes.

### 15.5 Remote controls, round 2 (what real use showed, 2026-11-25)
Haitham: reaching a spot with the touchpad-over-the-picture was hard and glitchy, and shortcuts (Alt+Tab, ⌘S, ⌘F)
were impossible. Also the Mac's unlock failed because H.I.B Input's Accessibility grant still named the old helper
binary (TCC csreq cdhash mismatch), and the phone wrongly said "check the password".

**Two control modes** (the switch sits on the Remote's top bar; remembered per computer):
- **Touchpad** (default): the lower part of the Remote is a big dedicated touchpad surface (like a laptop
  trackpad); the live picture sits above it (tap the picture to expand it full screen, swipe down to shrink).
  Relative moves with a pointer-acceleration curve (slow finger = precise, fast flick = far), sent at up to
  120 Hz with no smoothing delay. Gestures as §5 of the design (tap, two-finger tap = right click, two-finger
  scroll, double-tap-hold drag, three-finger swipe left/right = app switch: ⌘Tab / Alt+Tab).
- **Direct**: the picture fills the Remote; **tap where you want** → the cursor jumps there and clicks; long-press =
  right click; drag = left-drag; two-finger scroll; pinch zooms the view. Needs absolute moves (below).

**New `remoteControl` actions** (both computers):
```json
{"action":"mouse_move_abs","x":0.42,"y":0.17,"display":"<§7.1 id or \"\">"}  // fractions of that display
{"action":"key","keycode":55,"isDown":true}                                    // macOS virtual keycode, held until isDown:false
```
- `key` lets the phone **hold** modifiers (⌘/Ctrl, ⌥/Alt, ⇧, ⌃/Win) so Alt+Tab / ⌘Tab switchers stay open while Tab
  is tapped. Windows maps keycodes as for `keypress` (⌘ → Ctrl when ⌘-as-Ctrl is on; a held ⌘ + Tab on Windows sends
  **Alt**+Tab so the switcher works). On session end / link loss the computer releases every key held by `key`.
- **Shortcut row** on the phone (platform-aware labels): ⌘Tab/Alt+Tab (hold-to-switch), ⌘C, ⌘V, ⌘Z, ⌘S, ⌘F, ⌘W, ⌘Q /
  Alt+F4, ⌘Space / Win, Mission Control / Win+Tab, Esc, arrows; user can add custom combos.
- **Sticky modifiers** on the key strip: tap = next key only, double-tap = locked (highlighted) until tapped again;
  phone-keyboard characters typed while a modifier is active go out as `keypress` with modifiers (character →
  keycode via the US layout table), not as `type` text.

**Unlock errors:** add `"permission"` (the Mac's helper isn't allowed to type: Accessibility missing or stale).
Phone texts: `permission` → "H.I.B Input on <name> needs Accessibility again. On the Mac: Privacy & Security →
Accessibility → select H.I.B Input → remove (−) → allow it again." · `failed` → "Couldn't unlock <name>. Try again,
or unlock it at the desk." · `wrongPassword` → "<name>'s password changed — set up Unlock from phone again there."
The Mac also reports a stale grant in Settings and as a notification when the helper says `accessibility:false`.

## 18. One monitor, two computers (software KVM switch, 2026-12-21)
A monitor plugged into two computers (e.g. the Mac on HDMI, the PC on VGA) is one physical screen that shows one
computer at a time. H.I.B switches its input (like a KVM switch), knows which computer it shows, and arranges the
Room and Roam around that — so the cursor always goes where the eyes are.

### 18.1 Which monitor is which
- `screensInfo` and `ctlHello.screens` items of external screens gain
  `"monitor":"<PNP>-<PPPP>-<SSSSSSSS>"` from the EDID: manufacturer id (bytes 8–9 → three letters), product code
  (bytes 10–11, little-endian, 4 upper-case hex digits), serial (bytes 12–15, little-endian, 8 upper-case hex
  digits). Mac: `CGDisplayVendorNumber` / `CGDisplayModelNumber` / `CGDisplaySerialNumber` (the vendor number is
  bytes 8–9 big-endian). Built-in screens and screens with no EDID: no `monitor`.
- A screen is **shared** when another linked computer reports a screen that **matches** it (2026-12-21, real use: a
  monitor gives each input its own EDID — the VGA copy can carry another product code than the HDMI copy). Two keys
  match when the manufacturer (first three letters) is the same **and** either both serials are non-zero and equal,
  or the friendly `name`s are equal (trimmed, case ignored, not empty). Each computer pairs at most one of its screens
  with one of the other's (first match in screen order).
- The shared monitor's **id** on the wire (`monitorSwitch.monitor`, the Room's chip, settings) is the key reported by
  the lowest computer id (UTF-8 bytes) among its copies; every computer computes the same id and maps it back to its
  own screen for DDC.
- Computers log each linked computer's external screens' keys when they change (`[room] monitor <computer>: <name>
  <key>`; "no monitor ids — update H.I.B there" when it sends none), so a mismatch is visible in the log.
- (Before 2026-12-21: same `monitor` key only.) (Two identical
  monitors with serial 0 would collide; then the friendly `name` must match too and the first pair wins.)
- They also gain `"input":<n>` — this computer's input on that monitor as a DDC/CI VCP 0x60 value (0 = unknown) —
  and `"shown":true|false|null` — whether the monitor shows this computer now (null = can't tell).
- `ctlHello` is re-sent whenever `input` or `shown` changes.

### 18.2 Learning the inputs and what is shown
- Common VCP 0x60 values: VGA 1 = `0x01`, DVI 1 = `0x03`, DisplayPort 1 = `0x0F`, DisplayPort 2 = `0x10`,
  HDMI 1 = `0x11`, HDMI 2 = `0x12`, USB-C = `0x1B`. Only the low byte counts. Some monitors set bit 6 on what they **report** (a Lenovo
  L24e reads `0x41` while on VGA 1): a value `0x40`–`0x7F` whose low 6 bits are `0x01`–`0x1B` is that standard input.
- **Read:** each computer reads VCP 0x60 of each shared monitor at start, on display changes, 2 s after any switch,
  and every second (60 s before 2026-12-23: too slow when someone presses the monitor's own button). If the value equals another sharing computer's known `input` → `shown:false`. Otherwise this
  computer's `input` = that value and `shown:true`. A failed read → `shown:null` (many monitors answer only on the
  input they show; a computer that can't read **and** whose peer reads `shown:true` is not shown).
- **Guess** (no read yet): Windows from the connector (`QueryDisplayConfig` output technology: HD15 → `0x01`,
  DVI → `0x03`, HDMI → `0x11`, DisplayPort → `0x0F`); the Mac from a read only.
- **The user's choice wins:** the Room's input picker ("This Mac uses: HDMI 1") is stored per computer + monitor and
  sent as its `input`.
- **Which computer it shows** (all computers compute the same): the one reporting `shown:true`; if two do, the target
  of the newest `monitorSwitch`, else the lower computer id (UTF-8 bytes). Nobody reports true → the target of the
  newest `monitorSwitch` (if within 10 min), else **unknown** — unknown behaves exactly as before §18 (no hiding, no
  gluing of portals).
- **No DDC at all:** the Room's "It shows: Mac | PC" chip sets it by hand (sent as `shown` from the computer it
  names). Arranging works without DDC; only the switching needs it.

### 18.3 Switching
`{"type":"monitorSwitch","data":{"monitor":"<key>","to":"<computer id>","at":<ms timestamp>}}` (peer link, to every
computer that shares that monitor).
- The computer that starts a switch writes VCP 0x60 = the `to` computer's `input` itself **and** sends
  `monitorSwitch`; every receiver writes the same value too (whoever can talk to the monitor does it; writing twice
  is harmless). At most one write per monitor per 500 ms. A `to` whose `input` is unknown → no write; the Devices
  row says "Choose which input <name> uses" (opens the Room's picker).
- Right after a switch every computer treats the monitor as showing `to` (no waiting for reads), then confirms
  with a read 2 s later.
- **Two at once** (2026-12-23): `at` is never lower than any switch seen before + 1, so when two cross, the one with the lower `at` (the same: the lower
  `to`) gives way on every computer. Only against one known for 2 s or less: a computer that started again may have a slower clock.
- **Once more:** a read more than 1.5 s after a switch still says another input → the value is written a second time, once. A waiting write is dropped when a newer
  switch goes to a computer whose input isn't known.
- **The cursor goes with it** (keyboard too): after a switch started by the user, the cursor lands at the centre of
  that monitor on the computer it now shows (a Roam jump to that point; nothing when Roam is off for the pair).
- **Mac:** Apple silicon writes over `IOAVService` (I²C address 0x37, sub-address 0x51, message
  `84 03 60 00 <value> <checksum>`, checksum = XOR of 0x6E, 0x51 and the message bytes). Written for H.I.B; m1ddc
  (MIT) may be studied, credited in the source. Intel Macs: not supported (say so in the row).
- **Windows:** `GetPhysicalMonitorsFromHMONITOR` + `SetVCPFeature(0x60, value)` / `GetVCPFeatureAndVCPFeatureReply`
  (Dxva2); handles destroyed after each use.
- **Where:**
  - Hotkey **⌃⌥⌘M** (Mac) / **Ctrl+Alt+Shift+M** (PC), read on the controller's own keyboard like §12.5: switch
    the shared monitor (the one the cursor is on, else the first) to the next computer that shares it.
  - Mac menu bar menu and Windows tray menu: "Monitor: show <computer>".
  - Devices tab: a "<monitor name> · shared with <computer>" row with "Show <this computer> | Show <other>" and the
    status ("Showing PC-INTERN · VGA" / "Turn on DDC/CI in the monitor's menu to switch it from here").
  - Room: the chip on the shared monitor (18.4).
- **Follows the cursor** (setting "Switch the monitor when I move to a computer with no screen", default on): when
  the cursor arrives on a computer (crossing or jump) none of whose screens is shown, switch the shared monitor to
  it. Never switches while a mouse button is held.
- Log lines start `[room] monitor` (kept in the Mac log).

### 18.4 Room and Roam with a shared monitor
- **Glued:** the two copies of a shared monitor are one physical screen, so they sit on the same spot in the Room.
  Auto layout and every stored or received layout are corrected so the group of the computer with the higher id is
  offset to put its copy exactly on the other's copy (a `rev` bump only when the user moves something). Dragging a
  group drags the groups glued to it.
- **Drawn once:** the Room draws the copy of the computer it shows (unknown → the first computer's), with a chip
  under it: all its computers, "PC-INTERN / MacBook Pro", the one it shows bright, plus a switch button (⇄) and the input picker in its menu.
- **Dark screens:** a screen of a computer that the monitor is **not** showing (known, not unknown) is dark. Dark
  screens are left out of portals (§10.3) and of the §9.2 desktop edges — as a place to leave from and as a place
  to arrive at.
- **The cursor goes where the eyes are:** a computer's own cursor that lands on one of its dark screens (macOS often
  keeps a monitor listed after it switched away; a PC whose only screen is dark) crosses at once into the computer the
  monitor shows, at the same Room point (mapped into that computer's copy) — an ordinary Roam crossing (§9, §10.3),
  so it comes back the same way.
- A computer with **every** screen dark that sees its own mouse or keyboard used (not injected) crosses the same way
  to the computer shown (its centre point if the cursor's point maps nowhere).
- Phone: nothing new this round.

### 18.5 Settled (both apps; Windows 1.10.0)
- **Fields:** `monitor`, `input`, `shown` go only on screen items that have an EDID key (none of the three otherwise).
  `input` is this computer's input as it stands (the user's choice, else what a read taught, else the connector guess;
  `0` = unknown); a monitor that isn't shared is never read, so it says `shown:null`. Receivers treat a missing or `0`
  `input` as unknown and keep only its low byte.
- **Reads:** a value that is neither another computer's known input nor this computer's chosen input (when the user chose
  one) means a third source → `shown:false`, input unchanged. A computer that has never read that monitor successfully
  (no DDC) reports `shown` = (the newest switch's `to` is me), `null` with no switch — that is how the hand-set "It shows"
  chip works. (Windows also keeps, after a failed read, the `shown` the latest switch set; it gives the same answer.)
- **Which computer it shows:** for 4 s after a `monitorSwitch` is received (or started here), its `to` wins outright.
  Otherwise: one `shown:true` → that one; two → the newest switch's target when it is one of them (no time limit there),
  else the lower id; nobody → the newest switch's target if within 10 min; else unknown. The newest switch is the one
  started or received last, and every window counts from this computer's own receive time — never the sender's `at`.
- **One knows it isn't shown** (2026-12-23): of two computers, one says `shown:false` and the other can't tell → the other one is shown, also against an older switch.
- **Next:** with the computer shown unknown, the hotkey / tray go to the first computer (id order) that isn't this one.
- **Another computer's input** chosen in the Room is used here only while that computer reports `input:0` (its own report
  wins), so two computers never write different values.
- **Writes:** a write asked for within 500 ms of the last one waits; a newer value asked for meanwhile replaces it (never
  dropped). A repeat of the very switch already known is ignored.
- **Glue** applies whenever two computers report the same monitor — also while the computer shown is unknown; only the
  dark screens (and so the portals) wait for it to be known. It aligns **centres**: the higher id's group moves so its
  copy's centre lands on the lowest id's copy's centre (room mm, offsets rounded to whole mm, half away from zero); a
  group already moved for one monitor isn't moved again for another. It changes only the effective/arranged positions:
  the stored layout and its rev stay as they are until the user drags. §10.2 learning never moves a group glued to this
  computer.
- **Dark crossing** maps the point proportionally across the monitor (the same physical point; with the copies glued that is
  the same Room point). The way home stays on the dark screen: after `ctlRelease` the cursor waits there and crosses again
  only when this computer's own mouse moves. A dark screen is never an edge to leave by; it still counts in this computer's
  §9.2 bounding box.
- **Keyboard while every screen is dark:** the key that wakes it reaches the app in front here; the keys after it go to the
  computer shown.
- **Follows the cursor** is done only by the computer whose cursor arrived (the controller), after a crossing or a jump
  (a jump home included), never after `ctlRelease` or the watchdog. Edges and portals never lead onto a computer whose
  screens are all dark, so in practice this is the jump hotkeys.
- **The cursor goes with it** is done only by the computer where the user started the switch; when that computer is home and
  the monitor now shows it, the cursor stays where it is. A state change alone (a switch received, a read) never pulls the
  cursor over: a dark screen sends the cursor across only when that computer's own mouse (or, all dark, keyboard) is used.
- **Room chip:** known → "Shows: <computer>" and ⇄ (to the next computer); the chip opens a menu with "Show <computer>" for
  each and "<computer> uses: <input>" pickers. Unknown → "It shows: <A> | <B>"; picking one is an ordinary switch (writing
  the input the monitor already shows, or not writing at all without DDC, is harmless).
- **Devices row** (in the other computer's card): "<monitor> · shared with <computer>", "Show this PC | Show <computer>",
  status "Showing <computer> · <input>" / "Can't tell which computer it shows", and in amber "Choose which input <name>
  uses" (with Choose → Arrange) or "Turn on DDC/CI in the monitor's menu to switch it from here" (no read or write ever
  worked here). Settings ▸ Mouse & keyboard has the follow switch. Windows log lines start `Roam: monitor`.
- **Matching and the id (Windows 1.10.1):** matching follows §18.1 (maker + non-zero equal serial, or equal names). In
  `monitorSwitch`, the Room and settings the monitor is named by its id (the lowest computer id's key); ctlHello and
  screensInfo still carry each screen's own key, and DDC/CI reads and writes go through this computer's own key. A
  `monitorSwitch` naming the id or any copy's own key is understood. Windows logs `Roam: monitor <computer>: <name> <key>`
  per external screen of a linked computer when they change (or `… no monitor ids — update H.I.B there`), and `Roam:
  monitor this PC: <name> <key> · guess <input> · <connector>` at start and on display changes.

### 18.7 The mouse goes where the eyes are (2026-12-23)
- **On the Mac the computer whose screens it is stays, the other copy comes to it** (2026-12-24): rearranging displays in System Settings moves the shared monitor and the PC's copy with it, never the MacBook. The result is
  stored and sent as an ordinary edit (a new `rev`), so the PC still stands there when the Mac's picture leaves the monitor.
- After `ctlRelease` (someone used the other computer's own mouse) a cursor on a dark screen goes back there only once it was really moved (60 points).
Haitham: "left of my MacBook is that monitor. If it shows Windows, I enter Windows. If it shows macOS, the mouse appears there. And put something that moves while it loads."
- The place in the room never changes; what the mouse finds there is the computer the monitor shows (§18.4's dark screens do that).
- **Its own button:** reads every second; a new value counts once it was read twice (0.25 s later), no answer after three times (`MonitorWatch`, same cases on both). When the computer shown changes and no
  `monitorSwitch` within 8 s explains it, the computer whose own mouse is in use (away with it, or moved in the last 60 s on the Mac, 20 s on Windows; never one that is being driven) takes its cursor along as §18.3 does. Nothing is written to the monitor.
- **While it changes:** "Switching to <computer>" with a spinner at once, on the screens that don't change; a tick when a read says so; "The monitor didn't change. Try its own button" when a read after 6 s says otherwise. No answer isn't a no.

## 19. Take a picture: the phone's camera, for the computer that asked (2026-12-22)
Haitham: "in the top bar there should be … take a picture, so it will automatically open my camera, then I take a picture,
then it auto-sends to the device I did it from, be it MacBook or Windows."

### 19.1 Messages (main link `/socket`, primary and secondary computers alike)
```json
C→P {"type":"cameraRequest","data":{"id":"<uuid>","from":"<computer id, §2>"}}
C→P {"type":"cameraCancel","data":{"id":"<uuid>"}}
P→C {"type":"cameraState","data":{"id":"<uuid>","state":"opened|tap|sent|closed|failed","count":0,"error":null}}
```
- `opened` = the viewfinder is on the phone's screen. `tap` = Android wouldn't let H.I.B open it from the background, so a
  notification is waiting ("<computer> wants a picture"); tapping it opens the camera. `sent` after each picture that
  arrived (`count` = so far). `closed` when the person leaves. `failed` with `error` = `noCamera|noPermission|busy|sendFailed`.
- The picture is an ordinary Flick to the computer that asked (never to another one): `flickStart` (`kind:"image"`,
  `velocity:1800`, `exitXRatio:0.5`, `angle:0`) plus the §6.9 file transfer, with `"cameraId":"<uuid>"` in **both**
  `flickStart` and `fileTransferInit`.
- **Computer, when a file with its own `cameraId` has arrived:** it lands like any Flick (card, destination folder) **and is
  put on the clipboard**, so it can be pasted at once. Unknown `cameraId`: an ordinary Flick.
- A computer never takes the picture itself: only a finger on the phone's shutter does. There is no message for it.

### 19.2 On the phone
- Full-screen viewfinder (CameraX), nothing to set up: shutter, front/back, flash, a pill "To <computer>", close. The shutter
  sends straight away (no "use this photo?" step), the picture flies up and away, and the camera stays open for more.
- Opened by a computer while the phone is locked: it shows over the lock screen with the viewfinder only (nothing else of
  the phone can be reached or seen from it).
- Volume keys are the shutter as well. Pictures go through the app's cache and are deleted once they arrived; if sending
  fails, the picture is kept in the gallery (Pictures/H.I.B) and the person is told so.
- Quick Settings tiles: **Take a picture** (camera → the computer in use, §3.1) and **Send a file** (pick anything → the
  computer in use; with several computers, the picker sheet lets you change it). Both offered in the app with one button each.

### 19.3 On the computers
- Menu bar (Mac) / tray (Windows), and the app: **Take a picture** and **Send a file…**. While waiting: "Your phone's camera is
  open". Greyed with the reason when no phone is linked.

## 20. The assistant can use every computer (2026-12-22)
Haitham: "check my WhatsApp on my MacBook … it opens only my phone." The assistant (on whichever computer it was asked) looks at
and uses **any** of the user's devices: the phone over ADB as before, the computer it runs on directly, and the other computer
over the peer link.

### 20.1 Messages (peer link §3.3 only, after a valid `peerHello`)
`peerHello.data` gains `"agent":1` when the computer understands this section.
```json
A→B {"type":"agentDo","data":{"run":"<uuid of the task>","n":7,"op":"look","maxW":1280}}
B→A {"type":"agentDid","data":{"run":"…","n":7,"ok":true, …}}
B→A {"type":"agentDid","data":{"run":"…","n":7,"ok":false,"error":"off|busy|locked|permission|stopped|secure|notFound|failed","text":"<plain words, optional>"}}
```
| op | fields | reply (besides ok) |
|---|---|---|
| `begin` | `from` (computer name), `task` (≤ 200 chars) | `apps` as below, `front` |
| `look` | `maxW` (default 1280) | `image` base64 JPEG (quality ≈ 0.6) of the display with the front window, `w`, `h`, `front`, `title`, `elements` (optional) |
| `apps` | `query` (may be empty) | `apps`: `[{"name":"WhatsApp","running":true,"front":false,"windows":["…"]}]`, running ones first, ≤ 80 |
| `open` | `app` (a name from `apps`) **or** `url` (http/https only) | `front` |
| `click` | `x`,`y`,`button` left\|right, `count` 1\|2 | |
| `drag` | `x1`,`y1`,`x2`,`y2` | |
| `scroll` | `x`,`y`,`dx`,`dy` (wheel lines; +dy shows what is further down) | |
| `type` | `text` (any language; `\n` = Enter) | |
| `press` | `keys`, like `ctrl+f`, `cmd+space`, `enter`, `alt+tab` | |
| `end` | | |
| `files`, `give`, `openFile`, `copyFile`, `what` | §20.4 | |
- Coordinates are pixels of the last `look` image of that run. `elements` = lines `role "name" x,y` (centre points, ≤ 150).
- One run at a time (`busy`); a run that says nothing for 90 s ends by itself. `look` before anything else that has coordinates.
- `type` into a password field answers `secure` and types nothing. Text read on the screen is never written to a log.
- Key names: `ctrl alt shift cmd win enter esc tab space backspace delete up down left right home end pageup pagedown f1…f12`,
  letters and digits. Each computer uses its own (`cmd` on a Mac, `ctrl`/`win` on Windows); `cmd` arriving on Windows means `ctrl`.

### 20.2 The person stays in charge
- Setting on both: **Let my assistant use this computer** (default on). Off → `off`.
- While a run is on: a pill at the top of the screen, "Your assistant is using this computer", with **Stop** → every later op of the run
  answers `stopped`. Moving the real mouse or typing pauses the assistant until the hands have been still for 1.5 s.
- Sending, deleting, buying, calling and anything else that can't be undone is confirmed on the computer where it was asked
  (the assistant's existing rules).
- The first time pictures of a computer's screen would go to the model's maker (Google or Anthropic), the user is asked, once
  per computer.
- Log: `[assistant] <op> ok|<error>` (no text, no names, no pictures).

### 20.3 Settled (Windows, 2026-12-22)
- `elements` is a JSON array of strings, one line each; a disabled one ends in ` (off)`.
- A run belongs to the link that began it: the same `run` from another computer is `busy`. It ends 10 s after that link is gone.
  `end` always goes through, also while another op waits; an op without a run on (never begun, ended, or quiet for 90 s) is
  `failed` without a `text`, and `begin` with the same `run` takes it up again.
- Coordinates outside the picture are moved to its edge. One before any `look` is `failed` with `text` "Look at the screen first."
- Waiting for someone's hands happens inside the op, for at most 60 s, then `busy`: an asker waits at least 75 s for `agentDid`.
- `press` of a key that would write a character into a password field is `secure` too. After every `\n` or tab inside a `type`
  the field is looked at again. When it can't be told in time whether it is a password field, the text is typed.
- `permission` on Windows: the app there runs as administrator. A security prompt (UAC) on screen is `locked`.
- `open` of an app that runs already brings its window forward. A `url` without a scheme gets `https://`; anything but a web page
  is `notFound`.
- The pill isn't in the assistant's own pictures.
- §19: `failed` with `sendFailed` is about one picture and leaves the camera open; every other `failed` ends the request. A picture
  whose camera has closed already still goes on the clipboard.

### 20.4 Files, and asking once and for all (2026-12-23)
Haitham: "send this file from here to there", in any direction, and "I just give it permission once, always allowed".

Four more `agentDo` ops. They touch no screen: no `begin`, no pill, no waiting for someone's hands, and a long one keeps no other op waiting.
| op | fields | reply (besides ok) |
|---|---|---|
| `files` | `place`, `kind`, `query`, `minutes` | `files`: `[{"id":"…","name":"Plan.pdf","size":"2.4 MB","age":"5 min ago","place":"Desktop"}]`, newest first, ≤ 20 |
| `give` | `file` (an id from `files`), `to` (a device id, or `phone`) | answers when the file has arrived |
| `openFile` | `file` | |
| `showFile` | `file` | opens its folder with it chosen, any kind of file; a folder is opened (Mac 24 December 2026, Windows 2.5) |
| `copyFile` | `file` | |
- `place`: `selected` (what is chosen in the front Finder/Explorer window, or on the desktop), `clipboard` (copied files), `desktop`, `documents`,
  `downloads`, `screenshots`, `camera` (= Pictures); anything else = all of those folders and Movies/Videos.
- `kind`: `document` `photo` `video` `audio` `any`. `query`: words that are all in the name, in any order. `minutes`: 1 to ten years; the newer of
  changed and created counts. `minutes` doesn't apply to `selected` and `clipboard`.
- A folder is only listed when it is chosen or copied (`selected`, `clipboard`); `give` sends it as one zip. When macOS doesn't let H.I.B ask Finder what is
  chosen, the reply to `selected` has `"refused":true`.
- Left out: hidden and system files, folders like `node_modules`, `build`, `.git`. At most 5 folders deep and 4 seconds. Files that are only in
  the cloud are listed but never fetched for it.
- **A file is only ever named by an id that computer handed out**, never by a path. An id it doesn't know (any more) is `failed` with a `text`.
- `give` sends the way a dropped file goes. It takes as long as it takes: the asker waits as long as the link is up, up to 30 minutes. When it
  didn't arrive: `failed` with `text`.
  It ends early, and what is on its way is given up, when the link to the asker goes down, when `end` comes for its `run` (the asker sends it when the
  user presses Stop during a `give`), and on Stop or with the switch turned off on the asked computer: `stopped`.
- `openFile` is a double-click, but only for documents, pictures, video and sound. Anything that would run, and anything unknown, is `failed`.
- `copyFile` puts the file on that computer's clipboard, as if copied in its file window, to be pasted into a chat or a mail there. Any file: pasting doesn't
  run it.
- `off` and `locked` as for every other op. A computer that doesn't know these ops answers `failed` without a `text`.
- The assistant has `find_files` (with a device), `send_file` (from any device to any device; from the phone over ADB) `copy_file` (a file from
  elsewhere is sent there first) and `open_file`. "This file"
  is `selected` on the computer in front of the user. Sending to the user's own devices isn't asked for.

**Asking.** The question has three answers: *Yes, do it*, *Always* (yes, and never again for this kind: sending, deleting, calling, running and uploading, or the rest)
and *No*. One switch, **Do everything without asking me** (default off), is the yes to all of them. **Paying is always asked for**: there is no
*Always* on such a question, and whether pictures of a computer may go to the model's maker is asked as before (§20.2).

**The app's own check.** Before every press, key and text the asking app itself looks at what it would do (the Mac's `LiveGuard`, Windows'
`AgentGuard`; same words, same test list): sending, deleting, calling, paying, running and uploading are held back until a question about exactly that got a yes, whatever
the model believes. One yes is one press, within two minutes.
Paying stays held whatever is switched off. It is judged by the page (`AgentMoney.cs`, the Mac's `LiveMoney`), not by a list of shops: what stands beside what
("Total", "AED" and "5,000.00" may be three pieces), is there a sum, a card or a payee, is it a checkout or does it move money by its name, and is this a button that goes on? Its own words (Pay, Buy, Order, Subscribe, Renew, Top up…) on a
button always count; where a sum, a card or a till is, so do Send, Submit, Confirm, Continue, Enter and every button without words; beside a mere amount only what
plainly goes on with it (Confirm, Place; Continue only beside a price by the month). In a bank or a wallet looking around is free. Lines of a list, fields and pictures lead somewhere and don't pay. A yes to a named amount covers up to eight steps of that one purchase, two of
them final and never the same twice, as long as the page asks for that sum, in that currency, and names that payee; with several amounts and none named as the sum it is
asked again; a yes without an amount is one press, on a page that shows none. Both apps run the same list of
cases (`guard-cases.json`): what must be stopped, and an ordinary hour that must stay quiet. With several steps in one go it looks again before each.
Running is: text that ends in Enter, Enter, or pasting with a terminal or the Run window in front; Install, Run, Allow and Open anyway; in installers and
security windows also Open, Yes and Enter; a double-click on a program.
Uploading is: Open (or a double-click, or Enter) in a file window over a web page; Upload and Attach on a page; dragging or pasting a file onto one; an
address, opened or typed, that carries more than a search or a plain path (over 90 characters of query and fragment, a piece of the path that long, a login); over 1500 characters typed into a page. In a chat the user named
themself, or once there is a yes to sending in a chat, attaching isn't asked for: it only goes with the yes for sending, and until then waits like a draft.
When a payment is held back, the app remembers for two minutes what the page showed and adds it to the next question about it itself, not to one that is plainly about something else ("This would pay, order or book something. On the page: total AED 5000, AED 10. To: …"; the total first, six amounts at most),
whatever the model wrote. A yes then counts for exactly that page, if the question names its total, or one of its amounts where it calls none the total; where the page shows none, the question has to be about paying itself.
**H.I.B's own permissions are only for a person's hand.** While a computer's H.I.B shows the assistant's settings page or a question of the assistant,
that computer refuses every click, drag, key and text in H.I.B's own windows, whoever asks and whatever is allowed: `failed` with `text`. It looks again
before every press and every piece of a text.
The app's check asks the computer with the op `what` `{x,y}` (or without a point: where the keyboard goes), which answers
`{"label":"Send","role":"button","front":"WhatsApp","title":"Ali","search":true}`: the words of the button there (or of the button that has the focus), what it is (`button`, `link`, `row`…), the app and the
title of the window it lands in, and with `x2`,`y2` as well (a drag) the same of its end as `to`, `toTitle`, `toLabel`, `toRole`; and `search` when the field with the focus only looks something up. What is written in a field is never told. It
needs a `begin`, waits for nobody's hands, and every part may be missing: then the last `look` counts.

### 20.5 Folders, documents, pictures, scripts (2026-12-23)
Six more `agentDo` ops, like §20.4 without `begin`, pill or hands; `locked` while the computer is locked. `file` is always an id from a list, `path` a
folder's id or a path ("" = home, "Desktop/Work", "Documents"). A computer that doesn't know an op answers `failed` without `text`.
| op | fields | reply (besides ok) |
|---|---|---|
| `folder` | `path` | `count`, `files` (as in §20.4, ≤ 80, newest first; `size` is `folder` for a folder) |
| `read` | `file` | `text` (PDF, Word, text; ≤ 20 000 letters) |
| `write` | `path` ("" = desktop), `name`, `text` | `files` with the new one |
| `arrange` | `do` = `move` `copy` `rename` `zip` `trash` `new_folder`, `file`, `path`, `name` | `files` with the result |
| `picture` | `what` = `wallpaper` `screen` `window` `clipboard`, `name` | `files` with the new one, in Pictures/H.I.B |
| `script` | `lang`, `code`, `arg` (§37.1; before that `applescript` and `shell` on a Mac only) | `text` (≤ 8000 letters) or `failed` with `text`; 60 s; `end` with the same `run` stops it |
- **The computer itself keeps these, whatever the asking side allowed:** only the user's own folders and connected disks; never hidden folders, app data, the
  system. Links are resolved first. Main folders are never moved. Nothing is ever replaced ("name (2)"). `trash` is the Trash/Recycle Bin, never a real delete.
  Files that look like keys or password lists aren't read. It writes words, never something that runs, and a rename keeps the extension.
- **Scripts** run fenced in: no internet, no keys or app data, writing only in the user's folders. Apps that open the system (terminal, password managers,
  system settings, H.I.B) are closed to them; so are key presses, clicks and code inside pages, because those have to pass the money rule.
- The asking side asks before a script (whole text shown), a sending script and `trash`, unless the user allowed that kind once and for all. `read` and `script`
  need the same one-time yes as pictures of the screen: what they say goes to the model's maker. On Windows a yes given before files were part of it is asked for again.

## 21. What a device looks like (2026-12-22)
So that an app can draw the exact device (its shape, its screen, its wallpaper), each device tells the user's own other devices
what it physically is.

### 21.1 The `look` object
Every field is optional. A reader ignores what it doesn't know or can't use, and never fails because of it.
```json
{
  "kind": "phone|foldable|flip|tablet|laptop|desktop|allinone|mini",
  "maker": "samsung", "model": "SM-S948B", "name": "Galaxy S26 Ultra",
  "color": "#RRGGBB",
  "screen": {"w":1440,"h":3120,"mmW":73.0,"mmH":159.0,"corner":105,"cut":[[680,0,760,139]]},
  "pen": true,
  "monitors": [{"name":"L24-4e","w":1920,"h":1080,"mmW":527,"mmH":296,"builtin":false,"primary":true}],
  "wall": "<base64 JPEG>"
}
```
- `name`: the market name, only when the device itself knows it (never the user's own name for the device).
- `color`: the body's colour, only when the device truly knows it. Never guessed.
- `screen`: the device's own main screen, in px of its natural orientation, which is portrait on a phone (`w` > `h`: naturally landscape,
  like some tablets). `corner` = radius of the rounded corners in px. `cut` = the camera cutouts, `[left, top, right, bottom]` in px.
  - A foldable or flip that is closed leaves `screen` out rather than describe its cover screen.
- `pen`: true when it has a built-in pen; otherwise left out.
- `monitors` and `wall` are for computers only. A monitor's `w`, `h`, `mmW` and `mmH` are as it stands (turned: swapped); a size in mm that isn't
  known is left out. `builtin` = the laptop's own panel.
- `wall`: the wallpaper, a JPEG at most 1280 px wide and 160 KB before base64.

### 21.2 Messages
- **Phone → computer:** `look` (without `monitors` and `wall`) inside `data` of the `device` message the phone already sends to every computer:
  ```json
  {"type":"device","data":{"id":"…","name":"…", …, "look":{"kind":"phone", …}}}
  ```
- **Computer ↔ computer**, on the peer link (§3.3) only, both ways:
  ```json
  {"type":"peerLook","data":{"look":{…}}}
  ```
  Sent once right after `peerHello` was exchanged, and again when the wallpaper or the monitors change, at most once per 10 s per link.
  It replaces the earlier look as a whole.
- An app **must** ignore a message type it doesn't know on the peer link, and a `look` it doesn't know in `device` (the Mac and the Windows
  app have done so since the peer link exists).

### 21.3 Limits for readers
- A `peerLook` whose `data` is larger than 400 KB (as JSON text) is dropped.
- `wall` must decode as a JPEG of at most 4096 px a side, else it is left out.
- A reader keeps the last look it got, so a device that is away can still be drawn. A `device` message without a `look` keeps the known one
  only when it is the same phone (`id`).
- Never log a look.

## 22. What the phone's new app needs from a computer (2026-12-23)

Everything here is optional for a computer. The phone offers a thing only to a computer that says it can do it, so older apps on either
side keep working as they are.

### 22.1 A computer shows itself to the phone
- **Computer → phone**, once right after the phone's `device` message arrived, and again when the wallpaper, the monitors or `can` change
  (at most once per 10 s):
  ```json
  {"type":"look","data":{"look":{…§21.1, with `monitors` and `wall`…},"can":["undo","land"],"keeps":"Desktop"}}
  ```
- `keeps` (optional): the name of the folder flicks and pictures are saved in when nothing else is asked, as a person calls it: the last part of
  the path, at most 40 characters, no `/`. Send `look` again when that setting changes. Without it the phone says "Downloads" for a Windows PC
  and "Its usual folder" for a Mac.
- `can` lists what this computer understands beyond the basics: `undo` (§22.3), `land` (§22.2), and the words of §32.1. Leave out what isn't built yet; unknown words
  are ignored. A message replaces the earlier one as a whole.
- The phone drops a message larger than 400 KB (as JSON text), and the limits of §21.3 hold. It keeps the last look of each paired
  computer to draw it while it is away, and deletes it when the computer is forgotten. Never log a look.
- Without this message the phone draws the computer from what it knows already (`macInfo` type and model, `screens`).

### 22.2 Where a flick lands
- `flickStart.data.land`: `"desktop"` or `"clipboard"`; left out = the computer's usual place. The phone sends it only when `can` has `land`.
- **Computer:** `desktop` = the file is saved on the desktop (a free name when it exists). `clipboard` = saved in the usual folder **and** put
  on the clipboard, so it can be pasted at once. The card shows as always. A `land` it doesn't know: the usual place.
- With a `cameraId` (§19.1) that section's rule wins.

### 22.3 Taking it back
- **Phone → computer**, only when `can` has `undo`, and only for flicks of the last few seconds that arrived whole:
  ```json
  {"type":"flickUndo","data":{"ids":["<flickStart.id>", …]}}
  ```
- **Computer:** for each id that came from **this phone**: close its card, move the file it saved to the Trash / Recycle Bin (never delete it
  for good; leave it alone when it was changed since), and take it off the clipboard when the clipboard still holds exactly it. A link or text:
  close the card; an opened page stays open. Unknown ids are ignored. No answer.
- While a file is still on its way the phone sends the existing `fileTransferCancel` instead; no `can` is needed for that.

### 22.4 Change to §4 and §7: who gets a flick
- On the phone the one that is lit is the one that gets it; one function answers both.
  - Let go on a device, whatever the speed: that one. Everything of it that is drawn counts.
  - Thrown: the first connected device in that direction as they stand on the phone's screen, counted from where the throw began. One that
    isn't connected in that direction gets nothing, and nobody else gets it instead.
  - Held still beside every device, or pulled down: nothing is sent.
  - Straight up means the screen pointed at only when pointing is set up. "In use", "last used" and "main" no longer decide a throw by hand;
    they still do where there is no direction: the tiles, the widgets, the camera.
- Point setup no longer starts by itself. It is under Settings, Flick and files, Pointing.
- *Find* on a device's page (`findRingMac`, `findLocateMac`) goes to that computer, whichever link it is on.

### 22.5 Documents and text from the camera
- A document is an ordinary flick with `kind:"file"`, `mime:"application/pdf"`; or its pages as `kind:"image"`. For a computer that asked
  (§19) the phone always sends pictures, straightened, with the `cameraId`.
- Words read from a picture go as a `clipboardUpdate` to the chosen computer only (§16).

### 22.6 A computer without a name
- `desktopsList` never contains a computer the phone knows only by its address. It appears once it has said its name in `macInfo`.

## 23. Remote without gaps: lock screen, passwords, admin windows, waking, seeing (2026-12-23)
Haitham: "if I want to write a password on my Windows, my keyboard cannot control it … wake up the PC … I can type the password in the remote …
the remote department should not have any hindrance." Changes §9 ("can't drive the lock screen"), §15 (no picture while locked, `unlock` on Windows).

### 23.1 Why a part of its own
Windows keeps the lock screen, sign-in and "allow this app?" (UAC) on a separate desktop, and shields admin windows from normal programs. Only a
part running as the system may see and drive them. **H.I.B Guard** (name in the UI: "Lock screen and admin windows") is that part: the same
`HIB.exe --guard`, copied to `%ProgramFiles%\H.I.B\Guard\HIB-Guard.exe` (admins only may write there), a LocalSystem service with automatic start, and a worker
it starts in the active console session, which follows the input desktop (`OpenInputDesktop` + `SetThreadDesktop`), sends input with `SendInput` and
takes pictures of it. Set up once from H.I.B with one UAC prompt; "Turn off" and the uninstaller remove service, folder, firewall rule and keys.
- **Not on managed PCs** (domain, Entra or MDM): not offered, with the same words as unlock. Checked again by the elevated part and by the service at start.
- **Nobody but a device the person allowed can use it**, not even other programs of the same user (they could otherwise press Yes in UAC). So it doesn't
  listen to H.I.B's own window or pipe for input (a local pipe tells H.I.B only the state and the names of the allowed devices, and takes Stop): devices talk to it directly, over a sealed line of its own (§23.2), with keys only the system can read.
- A pill "● <device> is controlling this PC" on the normal desktop as long as a device drives it; Stop there ends it for 60 s. Everything is
  logged without keys or text. **The assistant never uses this line**: no password, no UAC answer by an AI (§20 stays as it is: `locked`).

### 23.2 The sealed line
TCP **6997**, all addresses, one firewall rule for exactly this program (private and domain networks, and the Tailscale adapter). Frames: `u32` little-endian length
(≤ 4 MB) + body. P-256 keys as X9.63 uncompressed points (65 bytes), base64 in JSON. `G` = the guard's long-term key (private part: file readable only by SYSTEM,
DPAPI under the system's own account; machine scope would let any user open a copy), `D` = the device's long-term key (Mac: Keychain; phone: Keystore-wrapped; one per device and PC).
1. Device → guard, plain JSON: `{"v":1,"device":"<device id>","e":"<ephemeral public key>","n":"<16 random bytes, base64>"}`
2. Guard → device, plain JSON: `{"v":1,"e":"<ephemeral public key>","n":"<16 random bytes>"}`; an unknown device gets exactly the same answer and fails at step 3.
3. `ikm = ECDH(eD,eG) ‖ ECDH(D,eG) ‖ ECDH(eD,G)` (raw X coordinates, 32 bytes each), `salt = SHA256(body1 ‖ body2)`, HKDF-SHA256 with info
   `"hib-guard-v1 d2g"` and `"hib-guard-v1 g2d"` → two 32-byte keys. From here every body is `ct ‖ tag16`, AES-256-GCM, nonce = 4 zero bytes ‖ `u64` big-endian counter
   per direction from 0, no gaps. First frame of the device: `{"t":"hi","name":"<device name>"}`; of the guard: `state` (below).
- 5 s for the handshake, 8 open handshakes at most, after 5 failures from an address 30 s of silence. Test vectors: `docs/guard-vectors.json` (made by
  Windows, checked by all three apps).
- Both sides check that every point they get is 04 ‖ X ‖ Y and on the curve. Until `hi` has opened, a frame is ≤ 4096 bytes and nothing is acted on; body1 and body2 are hashed
  exactly as they came. One frame that doesn't open (changed, sent twice, left out) ends the line. The name on the PC is the one the device had when it was allowed, not the one in `hi`.

### 23.3 Allowing a device (once, at the PC)
1. In H.I.B on the PC, "Set up" starts the elevated window. Per linked device it wants: PC → device over the existing encrypted link
   `{"type":"guardOffer","data":{"id":"<pc id>","commit":"<base64 SHA256(G ‖ r)>","port":6997}}`
2. device → PC `{"type":"guardKey","data":{"device":"<id>","name":"…","key":"<D>"}}` 3. PC → device `{"type":"guardReveal","data":{"key":"<G>","r":"<32 bytes>"}}`; the
   device checks the commit, else stops.
4. Both show the same six digits: first 8 bytes of `SHA256("hib-guard-pair" ‖ G ‖ D ‖ r)` as a big-endian number mod 1 000 000. The person compares and presses **Allow** in the
   elevated window on the PC and "They match" on the device. Only then either side keeps the key. (H.I.B's normal window only carries these messages; the elevated window decides.)
- `{"type":"guardState","data":{"state":"off|ready|managed","device":true,"desk":"user|lock|signin|uac","port":6997}}` PC → each linked device at link-up and on change; `device` = this device is allowed.
  `desk` is what is in front now, as in §23.4, only that `uac` here also means an administrator's window. H.I.B sends it from what it notices itself (Windows' lock events) and from its guard, also while no
  line is open and when there is no guard. While `desk` isn't `user`, an allowed device holds what is typed until its line is open and never sends it another way; at `user` nobody waits. A PC that doesn't
  send `desk` is taken for `user`.

### 23.4 What goes over it (JSON inside the sealed frames; a picture frame begins with byte 0x01 instead of `{`)
```json
G→D {"t":"state","desk":"user|lock|signin|uac","admin":false,"user":"<shown name or \"\">","screens":[{"id","x","y","w","h","main"}],"unlock":false,"drive":"on|off|stopped","cad":false}
D→G {"t":"drive","on":true}                       // from here this device's input counts; one device at a time, the newest wins
D→G {"t":"move","x":,"y":} {"t":"rel","dx":,"dy":} {"t":"button","b":"left","down":true} {"t":"wheel","dx":,"dy":} {"t":"key","usage":4,"down":true}   // as ctl* in §9.3
D→G {"t":"text","s":"…"}                          // Unicode typing (phone keyboard, password field); ≤ 512 characters; never logged, buffers wiped
D→G {"t":"see","on":true,"maxW":1600,"display":"<screen id or \"\" = main>"}   // pictures of that screen while the desk isn't "user"
G→D 0x01 ‖ u32 seq ‖ u16 w ‖ u16 h ‖ f32 cursorX ‖ f32 cursorY ‖ JPEG     // little-endian; only when something changed, ≤ 8 a second, newest wins
D→G {"t":"wakeScreen"}                            // lifts the curtain: display on, one harmless key
D→G {"t":"cad"}                                   // Ctrl+Alt+Del, only while the PC asks for it
D→G {"t":"ping","n":1} / G→D {"t":"pong","n":1}   // every 5 s; 15 s of silence closes; all held keys and buttons are let go on close
```
- `drive` in `state`: `on` = this device drives; `off` = nobody or another device does; `stopped` = someone pressed Stop at the PC, `drive` is refused until it says `off` again (60 s).
  Input of a device that doesn't drive is ignored and answered with a `state` (at most every 300 ms), so it notices; after `stopped` turned to `off`, or after another device took over, it
  sends `drive` again at the next press. Everything held down is let go when driving ends for any reason and whenever `desk` changes. A `text` of more than 512 characters is ignored whole, never cut. `see` and `drive` don't need each other.
- `cad` in `state` is true while the lock or sign-in screen says "Press Ctrl+Alt+Delete" first (servers, some managed settings; not a home Windows): offer the button then. `wakeScreen` sends it
  by itself on such a PC. The guard ignores `cad` anywhere but at the lock and sign-in screen.
- `x`,`y` of `move` are the PC's points like in `screens` (§9.3). `cursorX`,`cursorY` are fractions of the picture = of that one screen, so a tap at (fx, fy) is `move` to
  (`x + fx·w`, `y + fy·h`) of the screen that was asked for.
- `desk`: `signin` = nobody is signed in yet (after a restart), `lock` = someone is, `uac` = "allow this app?". `admin` = the window in front belongs to an admin program.
- **Who sends what where:** while `desk` ≠ `user` or `admin` is true, a device that is allowed sends its input over this line **instead of** `ctl*` / `remoteControl`. Otherwise as today.
  Shared mouse: the controller keeps the line open from `ctlEnter` on; crossing onto a locked PC (or one at sign-in, where H.I.B itself doesn't run yet) works, edges and the way home stay as they are.
  Keys are never written to a log, a clipboard or the activity list on any side.
- **H.I.B on that PC meanwhile:** it still takes `ctlEnter` while the PC is locked, answers pings and sends no `ctlRelease`; when the lock ends in the middle of it, `ctl*` simply goes on. What `ctl*` holds
  down is let go when the PC locks or only the guard reaches what is in front, because the "up" may come over the other line. What the guard does isn't a hand at the PC: no "used there", not "in use", and
  lock together (§12.5) stays quiet; a PC that locks while a device uses it by `ctl*` doesn't lock that device.
- The guard starts with Windows, before anybody signs in and without H.I.B: a device that knows the PC's last address and port may try the line without `guardState`.
- While `desk` ≠ `user` the phone's Remote and the Mac's window (§23.6) show the pictures of this line instead of the "locked" card.

### 23.5 Unlocking with a fingerprint on Windows
With the guard set up, `remoteHello.unlock` is `needsSetup` / `ready` on Windows too. Different from §15.1, all of it goes **over the sealed line only**: the guard then knows which allowed device it is, and
H.I.B in between can neither send its own key nor read anything.
1. The elevated window, beside a phone that is allowed: "Unlock with its fingerprint". It asks for the Windows password and gives it to the guard, which checks it (`LogonUser`, and that it belongs to whoever
   is signed in at the PC). H.I.B wakes the phone with `{"type":"unlockEnrollRequest","data":{"name":"<PC>","via":"guard"}}` over the ordinary link; that message carries nothing else.
2. The phone makes its key pair (as in §15.1), opens the line and within two minutes sends D→G `{"t":"unlockEnroll","publicKey":"<base64 X.509 SPKI, P-256>"}` → G→D `{"t":"unlockEnrollResult","ok":true}`.
3. To unlock: D→G `{"t":"unlockRequest"}` → G→D `{"t":"unlockChallenge","nonce":"<base64, 32 bytes>"}` → the finger → D→G `{"t":"unlockApprove","nonce":"…","sig":"<base64, DER>"}` over the UTF-8 bytes of
   `hib-unlock-v1|<PC's id>|<nonce>`, SHA-256 → G→D `{"t":"unlockResult","ok":true}` or `"ok":false,"error":"notSetUp|notLocked|busy|expired|badSignature|failed"`. A nonce lives 30 s and is good for one try.
- `unlock` in `state` is true only for the phone it is set up for. One phone at a time.
- The guard keeps password and public key sealed (DPAPI under the system account, files only SYSTEM reads), sends Ctrl+Alt+Del where it's asked for, lifts the curtain, has Windows show the password box
  (not the PIN) and types it. Not opened within 12 s counts as wrong; three in a row and it is forgotten. Removing the phone forgets it too.
- PIN-only accounts have no password to type: the window says so, and that the PIN can be typed over the line.

### 23.6 Seeing a computer from a computer
`/screen` (§15.3) also accepts a linked computer: same messages, sealed with that pair's peer key (`"from":"<computer id>"` in the first text frame, outside the seal: `{"from":"…","box":"<sealed screenOpen>"}`).
`from` must be linked right now. `remoteHelloRequest` works over the peer link too, and "Allow viewing and control" and Stop hold as for the phone.
Input from that window goes over the peer link as `remoteControl` (only from the computer that is looking), or over §23.2. The Mac gets a window "See <PC>": on the PC's device page, the desk and the menu bar.

### 23.7 Waking
- Every computer tells every linked phone and computer, at link-up and on change:
  `{"type":"wakeInfo","data":{"id":"<computer id>","nets":[{"mac":"AA:BB:CC:DD:EE:FF","kind":"wifi|cable","ip":"192.168.1.20","mask":"255.255.255.0","up":true}],"can":"yes|no|unknown","why":"adapter|bios|battery|modernStandby|\"\""}}`
  Kept with the device; `nets` only real adapters (no VPN, no virtual ones). Never logged in full.
- **Wake <name>** (device page, a throw or a click at a sleeping computer, the assistant's `wake_device`): the asking device sends the magic packet itself (6 × FF, 16 × the address; UDP ports 9 and 7, to
  255.255.255.255, the net's broadcast and the last address; three times in 2 s) **and** asks every device it reaches:
  `{"type":"wakeDevice","data":{"id":"<computer id>"}}` → that one sends the packet from where it is, with the addresses **it** knows, answers `{"type":"wakeSent","data":{"id":"…","ok":true}}`. This is how a phone far away wakes a PC at home:
  through a Mac, PC or phone that is at home and reachable (Tailscale). Not more than once in 5 s per computer.
  `"after":30` in `wakeDevice` = send it that many seconds later (≤ 60); then `wakeSent` comes at once and says that it will. "Test it" uses that.
- Then "Waking <name>…" for up to 60 s until its link or its guard answers; else say which it was: nothing at home could send it, or it didn't answer, with the one thing to check.
- **Windows** reads whether the adapter may wake it (`powercfg /devicequery wake_armed`, the driver's "Wake on Magic Packet"), the elevated set-up offers to switch it on, and says honestly when only the BIOS can. "Stay
  reachable when plugged in" (§15.4) is on by default with the guard: a PC that doesn't sleep needs no waking. **Test it** puts the PC to sleep and lets the other device wake it, after a yes.
- **Mac:** the packet works with "Wake for network access" on; H.I.B only reads that and shows where it is.

## 24. One AI key for all of a person's devices (2026-12-23)
Haitham: "the AI should be able to run from everywhere … all the devices are sharing the same API key, with different memory of course."
The key is typed in once. That device (the **giver**) copies it to the person's other devices, over the encrypted links they have already. Each one then runs the
assistant by itself, also when the giver is off. What the assistant remembers stays on each device; only the key travels.

### 24.1 Messages (main link `/socket` and peer link `/peer`, both ways)
- `{"type":"aiKeyState","data":{"v":1,"managed":false,"keys":{"gemini":{"has":"none|own|shared","from":"<id of the giver>","mark":"<12 hex>"},"claude":{…}}}}` at link-up and on every change.
  `mark` = the first 12 hex digits of SHA-256 over the UTF-8 bytes of `hib-ai-key|` + the key. `from` and `mark` only with `shared`. A device that never sent this is never given a key.
- `{"type":"aiKeyGive","data":{"provider":"gemini|claude","key":"…","from":"<giver's id>"}}` giver → device. Answered by a new `aiKeyState`.
- `{"type":"aiKeyTake","data":{"provider":"…"}}` giver → device: forget the copy.

### 24.2 Rules
- **An own key always wins.** A device where one was typed in keeps it. A copy is never passed on, and only the device it came from may replace it or take it back.
- The giver decides again at every `aiKeyState` and whenever its key or its switches change (`KeyShareRules`, same cases on every platform):
  theirs is `own`, or `shared` from someone else → nothing; sharing is off for it, or the giver has no own key → take back what came from the giver; `none`, or a copy with another `mark` → give.
- **A computer that belongs to a company or school** (`managed`, the test of §23) gets no key by itself. The person can switch it on for that one computer, and reads first that whoever runs it could read the key.
- "Use this key on all my devices" with a switch for each device. Removing the key takes the copies back; from a device that is away, at its next link-up.
- Kept like an own key: Keychain, DPAPI, Android Keystore. Never in a log, a setting, a backup or a notification. The log says `[key] gemini given to <name>` and no more.
- The daily limits belong to the Google project, so all devices share them.

### 24.3 Asking from the phone
The phone has no assistant of its own, sends no `aiKeyState` and so never gets a key: what is asked there is done by the assistant of one of the computers, with its tools, its checks and its questions. The phone shows what it does and answers for the person.
`aiKeyState` gains `"ask":true` when that computer has a key for the AI it uses and takes requests. The phone picks the computer whose name is in the request, else the one in use, else any with `ask`.
Main link `/socket` only; the asker is always the phone at the other end.
- P→C `{"type":"aiAsk","data":{"id":"<uuid>","text":"…"}}` (≤ 4000 characters)
- C→P `{"type":"aiAskState","data":{"id":"…","state":"working|done|failed|stopped|busy|noKey","status":"Thinking…","steps":[{"k":"thought|action|info|question|confirm|done|error","t":"…"}],"question":"…","choices":["…"],"confirm":"…","always":false}}`
  on every change, at most four times a second; the last 40 steps, 600 characters each; the answer (`done`) and a problem (`error`) up to 6000. `question` and `confirm` only while one waits. Sent again when the phone links up while a request of its goes on.
- P→C `{"type":"aiAnswer","data":{"id":"…","text":"…"}}` (no `text`: skipped) · `{"type":"aiYes","data":{"id":"…","ask":"<the words of confirm>","yes":true,"always":false}}` · `{"type":"aiStop","data":{"id":"…"}}`
- The assistant is told that its person is looking at the phone, not at this computer, so nothing is shown on a screen they don't see. Every request, here or from the phone, also gets the last four (15 minutes, 700 characters each,
  only in memory, only for the same AI): "now send it" has a meaning.
- **A yes is for the question the person read**: `ask` has to be the one that still waits, or nothing happens. Paying never has `always`.
- One task at a time per computer: `busy`. Only the phone's own request can be answered or stopped from there. The question also shows on the computer; whoever answers first, answers.

## 25. What the assistant keeps and does by itself (2026-12-23)
Haitham: "sharing the same API key, with different memory of course." So all of this stays on the computer where it was said. Nothing here is synced.
- **The user's own rules**: free text in the assistant's settings, at most 1500 characters, added at the end of the system prompt. They never lift a safety rule, and the prompt says so.
- **Memory** (`remember`, `forget`): at most 60 notes of 240 characters, only when the user asks. Refused: words for passwords and codes, twelve digits in a row, long mixed strings.
- **Routines** (`routine` add/list/remove): a request, a time, and days or one date; at most 20. Adding one is asked **every time**, also when everything else is allowed, because it works with nobody watching. It runs as an ordinary task with all its checks. Missed by more than an hour: let go. Waits up to 20 minutes for a task that is going on. A question nobody answers ends it after ten minutes.
- **Background jobs** (Mac so far: `start_job`, `check_job`): a shell command in one folder that isn't a whole main folder. The fence lets it read and write in that folder and its own temporary one and nowhere else among the user's things; no keys, `.env`, git hooks, Apple events, clipboard. The internet is asked for once per folder, always. Three at a time, an hour at most.
- **Claude Code** (Mac so far: `ask_claude_code`): asked every time. It runs with its own login and limits; H.I.B never lifts them.
- **News**: computer to phone, main link: `{"type":"aiNews","data":{"title":"…","text":"…"}}` when a routine or a job ended; title at most 80 characters, text 400. The phone shows a notification.
- **Pointing**: §25.2.

### 25.1 The assistant's light goes to the computer you name (2026-12-24)
Haitham: "whenever I tell you, go to JARVIS, the icon for the AI goes there."
`{"type":"assistantHere","data":{"on":true,"side":"left|right","mood":"listening|hearing|thinking|speaking|working|asking","x":0.4,"y":0.6}}` peer link, from the computer whose assistant it is: when it goes there (it uses that
computer, brings a file there, or was only told to go), when its mood changes, and every 4 s. `x`,`y` (0…1 of the main screen, optional): it clicks there. `{"on":false}`: it leaves.
- The computer that hears it draws the light: in through `side` (where the other computer stands), above the taskbar, to `x`,`y` and back. Gone after 13 s of silence or with the link. Clicks go through it, it never takes the focus, and it
  is left out of pictures of the screen. It only shows; it allows nothing.
- "Go to JARVIS" with nothing to do there is the tool `go_to_device`: it waits there until it is called back, has work elsewhere, or ten minutes passed. No screen is looked at for that.
- Drawn on Windows so far; sent by the Mac so far.

### 25.2 It shows you on the screen (2026-12-24)
Haitham: "He can write, he can point. If I ask him where is it, he can point it out for me." The user asked to see it, not to have it done: nothing is clicked. Ideas from Freefall's Guide mode and the NŪS
Companion's lasso (both MIT, read, no code taken); waiting for the click is ours.
- `agentDo` op `show`: `{"kind":"box|circle|underline|arrow|step|write|clear","x":…,"y":…,"x2":…,"y2":…,"says":"…","wait":false}`, points in the picture of the last `look`. `x`,`y`: the middle of the thing. `x2`,`y2` (0: none):
  the lower right corner of an area whose upper left is `x`,`y`; for an arrow where it comes from. Answer `{"ok":true,"id":3,"on":"Send"}`: `on` is the button the system found there. The mark goes around that button, not around
  the model's guess (over 30 % shared with a given area, or under the point; never something over 30 % of the screen).
- op `shown`: `{"id":3}` → `{"ok":true,"pressed":false,"there":true}`. With `wait` a mark breathes and stays a minute, until the person pressed there; the assistant asks every 0.35 s and then shows the next step on the new screen.
- The assistant's light flies there (0.42 s) and draws the line itself (0.4–1.1 s); then it stands beside it. Marks go by themselves: 12 s, a step 30 s, a card 14–60 s by its length. One thing at a time: what was pointed at more
  than 3 s ago makes room; steps are counted and stay; one card; at most 8. Before the assistant clicks anything itself they are gone.
- Words: 90 characters on a mark, 600 on a card. **Nothing on the screen in H.I.B's name ever asks for a password, a PIN, a card number or a code** (English and Arabic): refused.
- Clicks go through, the focus stays where it is, the assistant's pictures of the screen don't have it. Not on the phone.
- An H.I.B that doesn't know `show` answers `failed`: the assistant then says in words where it is.

## 26. One clipboard, also without the phone (2026-12-24)
Haitham: "universal clipboard across devices." §16 stays; this closes its gaps: two computers shared nothing while the phone was away, copied files and formatting stayed behind, and a copied password was kept like any other text.
Peer link §3.3, after a valid `peerHello`; `peerHello` says `"clip":1` when a computer knows §26 and §27, and only such a computer gets these messages.
- `{"type":"clip","data":{"text":"…"|"png":"<base64>","html":"…","secret":true,"id":"…","ts":…,"origin":"…"}}`: sent at once to every linked computer when the person copies here, and on link-up (§16.2 catch-up, never to its `origin`).
  The rules of §16.2 decide (`via=direct`). Whoever gets one passes it on, as the same `id`, only to one that can't get it otherwise: a clip from the phone to a linked computer the phone isn't connected to, a clip from a computer the phone isn't connected to to the phone. The same `id` arriving twice is ignored.
- `html` (≤ 500 000 bytes): the same text with its formatting. Both are put on the clipboard. When the plain one came first through the phone (same `id`, still on the clipboard), the formatting is added to it.
- `secret`: the app that copied it asked for that (Mac `org.nspasteboard.ConcealedType`; Windows `ExcludeClipboardContentFromMonitorProcessing` or `CanIncludeInClipboardHistory` = 0). It is pasted like anything else,
  is marked the same way where it lands (phone: `EXTRA_IS_SENSITIVE`), and is in no history, card or notification of H.I.B's. `clipboardUpdate` carries it too.
- **Files.** `{"type":"clipFiles","data":{"id","ts","origin","files":[{"name":"Plan.pdf","size":1234}]}}`: files were copied: at most 50, 200 MB together, no folders; names only, never a path. The newest offer counts, for 10 minutes, and only while nothing newer was copied here.
  They are fetched when the person comes to that computer, not before: `{"type":"clipFilesGet","data":{"id":"…"}}` → `{"type":"clipFile","data":{"id":"…","i":0,"at":0,"b":"<base64, ≤ 96 KB>","end":false}}` in order, `{"id","gone":true}` when they aren't there any more.
  They land in H.I.B's own cache (names made safe, never more bytes than announced) and go on the clipboard when all are there. Over 5 MB something moves on the screen meanwhile. The cache is emptied by §29.
- The clipboard's change number is looked at twice a second (it costs nothing while nothing changed).

## 27. Carry on where you were (2026-12-24)
Haitham: "zero-config handoffs." Nothing to set up: who comes to a device is asked whether to go on with what was in front on the one they left.
- Peer link and main link: `{"type":"nowAsk","data":{}}` → `{"type":"nowHas","data":{"key":"…","app":"Safari","kind":"page|file","what":"example.com|Plan.pdf"}}`, or `{}` for nothing. `{"type":"nowGet","data":{"key":"…"}}` → `{"type":"nowTake","data":{"key":"…","url":"https://…"}}`; a file comes as an ordinary Flick.
- **The address is only sent when the person says yes.** Before that only the site's name. Never offered: private windows (as far as the browser says it is one), anything but http and https, files outside the home folder, over 200 MB, or that would run.
- **When:** a computer that wasn't in use for at least 120 s is (§3.1), and another was within 15 minutes; or the shared mouse has been there for 1.5 s. The phone asks when H.I.B is opened.
- **Not a nuisance:** the same thing is offered once; five minutes between two; after three in a row that nobody took it only stands in H.I.B's window and menu, until one is taken there.
- Shown for 10 s at the bottom: "Continue from MacBook · youtube.com" with one button. Settings: "Offer to carry on where I was", on by itself.

## 28. What you usually do next (2026-12-24)
Haitham: "predictive action triggers." Counted on each device for that device; it never leaves it, and holds no words, names of files or addresses: only which button, when, and what happened just before (§28.1). "Forget it all" in Settings.
### 28.1 The rule (the same everywhere, so it can be explained)
- A **moment** is a time (±60 minutes, on workdays or on days off) or an event in the last three minutes (`arrived`, `phone`, `monitor`, `woke`).
- A button belongs to a moment when it was pressed there on at least **3 different days**, and on at least **60 %** of the days (time: the last 14 of that kind on which H.I.B ran; event: the last 14 on which it happened) since the first time.
- Shown: the best two that can be done now and weren't done in this moment yet today. A press on the × costs it two more days.
- It says why: "Most workdays around 9:00".
### 28.2 By itself
After a suggestion was taken three times: "Do this by itself?" Only a yes makes it so, and only for what can be undone and disturbs nobody: turning the shared monitor, hearing the phone here, quiet notifications, sharing the mouse.
Never by itself: sending, ringing, locking, calling, deleting, paying, unlocking. It says what it did, with Undo; undone twice, it stops.

## 29. It looks after itself (2026-12-24)
Haitham: "ambient maintenance." When nobody has touched the device for 5 minutes, at most every 6 hours, first 20 minutes after the start. Only H.I.B's own things, nothing of the person's:
- files from other clipboards (§26) older than a day, and transfers that were never finished and are older than a day;
- wireless-debugging ports that refused 12 times in a row are forgotten (the phone says its new one);
- known devices that should be linked and aren't: dialled again now; the input helper that doesn't answer: started again;
- pictures and pages kept only to be quick are let go when H.I.B uses more than 600 MB and its window isn't seen.
Said only when the person has to do something: less than 5 GB free here (once a week). Settings › General: "Looks after itself", when it last did and what it found. Log: `[care] …`.

## 30. Bigger, in the middle, over the whole screen (2026-12-24, adds to §25.2)
Haitham: "make the font bigger, make it centered, make it times 10 bigger, it should cover the whole screen, seamlessly." `show` (§25.2) also takes:
- `on`: the words on the thing itself ("Send"). It is looked for in the app in front as it is now: the same words before a part of them, of several the one nearest to `x`,`y`. A picture's place is only close and may be old.
- `size`: 1 is normal, 0.6 to 40. A card gets the largest letters that size allows and the screen has room for; from 8 on it covers the whole screen. Marks get thicker lines (up to 3 times) and larger words (up to 4 times).
- `place`: `center`, `top`, `bottom`, `left`, `right` or two of them. `stay`: until it is cleared.
- `kind: "change"`: the last thing drawn (a card before a mark), also one that went by itself: `size` multiplies, `place` moves, `says` rewords. It keeps its `id` and grows from where it is. Nothing there: `ok:false`, with a sentence that says to draw it again.
- Writing and changing need no look at the screen first.

## 31. Moving a call (2026-12-24)
Haitham: "I'm on a call, put it on my MacBook, use the MacBook's camera."
- The call app moves the call, because only it can: Teams (Join on the bar of the running call, then "Transfer to this device"), Meet ("Switch here"), Zoom where it offers it. From then on it is a call of that computer: its camera, microphone and speakers, chosen in the call's own window. The assistant (§20) does the pressing on the computer that was named, and checks that the call is there.
- The same account has to be signed in there.
- Android lets no app put another camera or microphone into a call that stays on the phone, or hand on the call of an app that has no such button. For those the phone's screen is shown in a window (its app may keep its sound to itself), and the assistant says so.
- The words are the same on the Mac (CallMove.swift) and Windows (PhoneAgentController.cs).

# Premium, and yours (§32 to §36, 2026-12-24)
Written before any of it was built, for the three apps at once. Where an app finds that something can't be so, it changes the text here first.

## 32. The look, shared (2026-12-24)
Haitham wants to customise once, and have it on every device by itself. One record per person: the landscape, where every device stands on the desk, which are left out, how each one acts, the bubble's corner.
Every device has the whole record and shows it also when it is alone.

### 32.1 Who understands what: `can`
One list of words says it, the same on every link. An app sends the messages of §§32–36 **only** to a device whose list has the word (an older phone would take an unknown message for a request and answer the wrong computer).
| who | where |
|---|---|
| computer to computer | `peerHello.data.can` (new) |
| computer to phone | `look.data.can` (§22.1). `look` is now sent also when there is no wallpaper or model to tell, and once more when the list changes |
| phone to computer | `device.data.can` (new), in every form of `device` the phone sends |

Words: `style` (§32), `music` and `sound` (§34), `files` (§35), `air`, `gaze` and `near` (§36). Leave out what isn't built, or what the person switched off here. Unknown words are ignored. Never over the BLE fallback.
- **Phone:** these messages go to the computer they are meant for, not to "the primary"; and none of those that arrive makes that computer the one that asked last (`NON_REQUEST_INBOUND`).

### 32.2 The record and its message
Peer link and main link, both ways:
```json
{"type":"style","data":{"v":1,"now":1798000000000,"set":{
  "scene":{"v":"meadow","t":1798000000000,"by":"phone"},
  "stand.work pc":{"v":{"x":-420,"z":300,"turn":12},"t":1797999000000,"by":"Studio Mac"}}}}
```
- `set`: fields. The key says what, `v` its value, `t` when it was changed (ms since 1970), `by` the id of the device it was changed on. `now`: the sender's clock as §32.4 understands it, at the moment of sending.
- **Device ids** as they are used already: `phone`, or the computer's `peerHello` id. In a key A–Z are written small, everything else stays (`stand.work pc`), so keys are compared byte for byte. `by` is written as it is. What stands for "me" inside an app (`self`, `case`, `screen:…`) never goes out.
  A monitor two computers share (§18.1) is `monitor:<its id>`, small letters too. An id may contain dots: the device is everything after the first dot (after the second one for `act`).
- Whole numbers only.

| key | value | without it |
|---|---|---|
| `scene` | an id of §33.1 | `blue` |
| `scene.time` | `auto` `dawn` `day` `dusk` `night` | `auto` |
| `scene.wind` | 0–100 | 45 |
| `stand.<device>` | `{"x":-1000…1000,"z":0…1000,"turn":-60…60}` (§32.5) | automatic |
| `hide.<device>` | `true` / `false` | `false` |
| `act.<event>.<device>` and `act.<event>.*` | §32.6 | §32.6 |
| `bubble` | `true` / `false`: the music bubble (§34) | `true` |
| `bubble.corner` | `topRight` `topLeft` `bottomRight` `bottomLeft` | `topRight` |

- `v: null` = as if it had never been chosen. The field stays, with its `t`, or an older value would come back from a device that was away. After 180 days it may be let go.
- **Later versions:** a key an app doesn't know is kept, saved and passed on like any other. A value it doesn't know (a new landscape) too: it is kept as it is and *shown* as if nothing had been chosen. Only the person's own change overwrites it.
- **Broken:** a field without a whole `t` between 1 and 4102444800000 (the year 2100), without a `by` of 1 to 100 letters, with a key over 160 letters, or a `v` that isn't null, a yes/no, a whole number, a text up to 64 letters or a flat object of at most
  8 such things is left out; the others count. A message over 64 KB, or with a `v` (the outer one) that isn't a number ≥ 1, is dropped. The record holds at most 400 fields; when it is full, the oldest `null` goes.
- **Never in it:** names given by a person, titles, files, addresses, wallpapers, keys; nor a choice that opens something up: camera, microphone, files, follow me, sound (§§34–36) are switched on at each device by itself. Never logged, only `[look] 3 changed by <device>`.

### 32.3 Whose change counts
**Field by field: the higher `t`. The same `t`: the lower `by`, compared as UTF-8 bytes. The same `t` and `by`: it is the same change, nothing happens.** The order in which messages arrive never matters. The cases are in `style-vectors.json`; every app runs all of them.
- **On link-up**, once the other side's `can` is known: both send the whole record (also `"set":{}`).
- **On a change:** at once the fields that changed, to every linked device that has `style`. Something being dragged is sent when it is let go; a slider at most twice a second and when it is let go.
- **Passing on:** whoever takes over a field sends exactly those fields, unchanged, to its other links with `style`, not to the one it came from. What changed nothing goes nowhere, so nothing goes round in circles.
- **While the phone sleeps** (§17) nothing of this is sent to it. On `idle:false` it gets the whole record once, if anything changed meanwhile. (Not "the newest message": the ones before it said other things.)
- Saved as it is on the wire, within a second. It is shown at once, not when it is saved.
- **Shown moving:** what comes from another device is animated like one's own change. If the person is just dragging that very thing here, their hand counts until they let go; that is then the newer change.
- **Switch**, at each device by itself: "Same look on all my devices" (on). Off: `style` leaves `can`, nothing is sent or taken, the record stays as it is. On again: §32.3 from the start, the newer change wins as always.
- A computer whose name (and so its id) changes writes its own `stand`, `hide` and `act` fields under the new id and `null` under the old one.

### 32.4 Clocks that differ
The phone's clock is the one that counts; a computer's own may be minutes wrong.
- **skew** = phone's `now` − this computer's clock, learned from every `style` the phone sends, kept across restarts. Ignored when it differs by less than 2000 ms from the one known (that is the network), or when `now` lies outside 2025…2100. On the phone it is 0, and on a computer that never met one.
- **Stamping a change made here: `t` = the larger of (this clock + skew) and (the `t` this field has now + 1).** So a change always beats what the person saw when they made it, however wrong a clock is or was.
- Only one's own changes are stamped. **Nothing that arrives is ever corrected**: it would no longer be the same change everywhere.
- What stays possible: the same field is changed on two devices that can't reach each other, while one has a wrong clock it hasn't learned about yet. Then the "newer" of the two may be the wrong one. No other field is touched by it.

### 32.5 Where devices stand
- `x`: −1000 the left end of the desk, 0 the middle, 1000 the right end. `z`: 0 all the way back, 1000 at the front. The point is the middle of the body's foot. `turn` (left out = 0): degrees, seen from above, clockwise.
- Each app spreads this over the desk it draws (width between the outermost places its automatic arrangement may use, depth likewise). A tall phone picture has rows: it takes the same numbers over its own width and depth.
- **Automatic first, then by hand:** every body gets its automatic place as if nothing were placed; those with a `stand` then go to theirs. So putting one device somewhere never makes the others jump.
- **Two that would stand inside each other**: move the camera back a little first, then push them apart (never changing who is further left or further in front), then draw both up to 15 % smaller. This is only drawn, never written back.
- What belongs to a computer (its own monitors, its case) keeps its place beside it and moves along. A shared monitor has a place of its own.
- It is the picture of the desk only. Where the mouse crosses is the Room (§10) and stays as it is.
- **Moving one:** press and hold (phone), or "Arrange" and drag (computers); it lifts, follows the finger with a spring, and stands down where it is let go. "Tidy up" sets every `stand` to `null`.
- **`hide`:** not drawn, on any desk. It stays linked and stays in every list, and can still be chosen as a target there. If all were hidden, the device in the person's hand is drawn all the same. Back again: the list "On the desk" under the arranging.
- A device in the record that isn't known here (yet): nothing is drawn, the field is kept.

### 32.6 How a device acts
The body of a device on **every** desk moves when something happens **at that device**. A choice for one device goes before the one for everyone (`*`), that before the usual one. The body whose message or call it is does it fully; `*` never makes all of them do it at once.
| event | when | choices | usual, phone | usual, others |
|---|---|---|---|---|
| `message` | a notification arrived there, or is shown there for the phone | `none` `glow` `nod` `hop` `shake` `buzz` `note` | `buzz` | `nod` |
| `call` | it rings | `none` `glow` `ring` | `ring` | `glow` |
| `file` | something landed there | `none` `glow` `nod` `catch` | `catch` | `catch` |
| `music` | it plays | `none` `glow` `breathe` | `breathe` | `breathe` |
| `low` | 15 % or less and not charging | `none` `glow` `dim` | `dim` | `dim` |
| `press` | the person presses it | `forward` `lift` `still` | `forward` | `forward` |

- `buzz` is what the phone does today: hop and shake, 0.9 s, its light swells. `ring` is the same every 1.6 s for as long as it rings, at most 20 times. `forward` is today's coming forward. **These three are what he praised: they stay as they are, to the frame.**
- `glow`: the screen's light to 1.6 times and back in 0.9 s. `nod`: a lean of 6° forward and back, 0.55 s. `hop`: up by a tenth of its height and down with one small bounce, 0.55 s. `shake`: ±3.5° around its own middle, five times a second, 0.7 s, fading.
  `note`: a small blank card of light rises from its screen, stays 2.6 s and sinks back; what the message says is never in it. `catch`: a nod, a flash, and the picture that arrived (or the sign for its kind) on its screen for 2.6 s.
  `breathe`: the light swells and falls by a tenth every 4 s while it plays. `dim`: the light at 55 %, slowly up to 70 % and back every 5 s. `lift`: up by a twentieth and towards you, and its page opens. `still`: only its page opens.
- `breathe` and `dim` follow the clock of the landscape: they keep no desk awake (§33.6), and at rest the body has its middle light.
- Springs, not timetables: the same event again during the movement gives it another push instead of starting over. **Reduced motion:** everything that moves becomes `glow` with one soft swell; `forward` becomes a cross-fade.
- An event is not a message of its own: an app moves a body for what it already hears (notifications, calls, transfers, `music`, `desktopActivity`). What it doesn't hear, it doesn't show.
- Choosing: "When a message comes" with the device itself doing each choice as it is touched.

### 32.7 Three times, from beginning to end
**A new landscape on the phone.** The phone had `scene` from the Mac, `t` 1797999000000. The person picks the sea:
```json
phone → every computer with style: {"type":"style","data":{"v":1,"now":1798000000000,"set":{"scene":{"v":"shore","t":1798000000000,"by":"phone"}}}}
```
The Mac takes it over and passes it on to the PC, which has it from the phone already: the same `t` and `by`, nothing happens.

**Two changes while apart.** The Mac was closed. At the desk the PC moved the phone (`stand.phone`, `t` …100); on the way the phone put the phone back to automatic (`stand.phone` null, `t` …900) and hid the PC (`hide.work pc`, `t` …950). When they meet, both send everything. After it both have:
```json
{"stand.phone":{"v":null,"t":1798000000900,"by":"phone"},"hide.work pc":{"v":true,"t":1798000000950,"by":"phone"}}
```

**A PC whose clock is an hour behind.** It hears `"now":1798003600000` from the phone while its own clock says 1798000000000: skew = 3600000. The person now changes the wind there, which was last changed (by the phone) at 1798003500000:
`t` = max(1798000005000 + 3600000, 1798003500000 + 1) = 1798003605000. Without the skew it would have been 1798003500001: still newer than what it changes, so even then nothing would be lost.

**An older app** says no `style` and gets nothing. It keeps its own look; everything else goes on as before.

## 33. Landscapes (2026-12-24)
Haitham wants a living landscape behind the desk, gentle, on every device. The desk in the original blue stays, and stays what everybody starts with.
Pictures of all of them: `landscapes-pictures/wide.webp` (dawn, day, dusk, night) and `tall.webp`.

### 33.1 The list
| id | number | what it is |
|---|---|---|
| `blue` | 0 | the room as it is today, to the point |
| `meadow` | 1 | grassland; the wind runs over it in waves |
| `peaks` | 2 | snowy mountains, mist drifting between the ridges, a dark line of firs in front |
| `shore` | 3 | a calm sea, a low coast far away, small waves running out on the sand |
| `dunes` | 4 | dunes under a clear sky, made for the night: stars and the Milky Way |
| `aurora` | 5 | northern lights over a dark lake and low snowy hills |

An id is never reused for something else. One that isn't known here is shown as `blue` (§32.2).

### 33.2 One drawing, three apps
The landscapes are **one program**, so that they are the same picture everywhere, and it is here:
- `landscapes.frag`: land and sky, into a picture of its own (`land`), smaller than the window and at most 30 times a second.
- `landscapes-desk.frag` and `.vert`: the desk in front of it, over the whole window, as often as the desk itself is drawn. They take the place of `room.frag` and `room.vert`; with `scene` 0 the picture is the same as before (compared: no point differs by more than 1 of 255).
- `landscapes.json`: colours, hours, and test values for the functions of §33.4.

The phone (OpenGL ES 3) and Windows (OpenGL ES 3 through ANGLE, or OpenGL 3.3 with another first line) run these files as they are. The Mac writes the first in Metal, line by line, under the same names, and draws `land` as the background of its scene; its floor takes the desk part. What is changed is
changed here first and then in all three. An app that can't run them (no OpenGL ES 3) keeps `blue`. Nothing else: no video, no pictures to download, no weather from the internet, no asking where the person is.

### 33.3 Where things are
All in parts of the picture's height, 0 at the bottom.
- `edge`: where the desk ends: the line one unit behind the feet of the device furthest back, as the camera sees it. The camera (its `shift`) keeps it between 0.40 and 0.72, or there is no room for a sky. On the phone the devices stand a little lower for that.
- `wide` = width / height. `zoom` = `wide` / 1.2, at least 0.52, at most 1: in a tall picture everything is drawn smaller, so that it has a sky as well.
- `horizon` = the smaller of 0.86 and `edge` + 0.13 · max(0.65, `zoom`). It is higher than the true one of a camera that looks down; nobody sees that, and everybody sees when there is no sky.
- The desk hides everything below `edge`: dark glass that gives back a little of the land, with a thin line of light where it ends. **No landscape ever lies over a device or in front of the desk.**
- When the camera comes forward to a device, the land is drawn 3 % larger at most and moves by at most 1.5 % of the width against it, with the same spring. It is far away.

### 33.4 Light, wind and dice: the shared formulas
Pure functions, the same in all three apps; `landscapes.json` ▸ `check` has values to test them with (`wide` of its suns is `w` below: 0.888 is a phone of 0.4615).
- **smooth(a, b, x)**: k = (x − a) / (b − a), held between 0 and 1; k·k·(3 − 2k).
- **Hour** h: the device's own local time, 0…24 with parts. With `scene.time` other than `auto` the hour of `fixed` (dawn 6.6, day 11, dusk 18, night 22.5). Worked out once a minute.
- **Colours** at h: `hours` lists points in time; between two of them each colour channel (0…255, as written, no gamma) goes from one set to the other with smooth. `stars` likewise, divided by 100.
- **Sun and moon** (`sun` = x, y, amount, moon?), measured from the middle of the horizon, `w` = `wide` / `zoom`:
  - 5.6 ≤ h ≤ 18.9: u = (h − 6) / 12.5; x = (u − 0.5) · 0.62 · w; y = 0.52 · sin(π·u) + 0.012; amount = smooth(−0.05, 0, y); moon 0.
  - else: m = ((h − 18.9 + 24) mod 24) / 10.7; x = −(m − 0.5) · 0.62 · w; y = 0.36 · sin(π·m); amount = smooth(0.02, 0.12, y); moon 1.
  - `aurora` and `blue`: all 0. It is the light of a picture, not astronomy: the same everywhere on earth, all year.
- **Wind**: `wind` = `scene.wind` / 100, followed with 1.5 s of delay. `air` grows by dt · (0.05 + 0.33 · `wind`) and is never worked out as time × wind, or everything would jump when the slider moves. `time` grows by dt. dt is at most 0.1 s, so nothing leaps after a rest.
  `time` starts anywhere from 0 to 600 and `air` at a fifth of it; after 36 000 both start again behind a cross-fade.
- **Dice** (`grain`): 256 × 256 numbers from 0 to 255, made once at the start with whole 32-bit numbers without sign, so they are the same on every machine:
  ```
  mix(v)     v = v xor (v >> 16);  v = v · 0x7FEB352D;  v = v xor (v >> 15);  v = v · 0x846CA68B;  v xor (v >> 16)
  dice(x, y) = mix( ((x and 255) · 0x9E3779B1)  xor  mix((y and 255) + 0x632BE5AB) ) >> 24
  ```
  Kept as a texture with four channels, read point by point (nearest, repeating, no mipmaps, no colour space): dice(x, y), dice(x+1, y), dice(x, y+1), dice(x+1, y+1). dice(0, 0) = 234.
- **noise** and **fbm** (noise in layers) are in the file. Every hill, cloud and gust comes from them, so the same place looks the same on all devices.

### 33.5 Colours, and words over them
Six colours for each time: the sky at its top, its middle and low down; the land far away and near; the light. The table is made from `landscapes.json`; the file counts.
| | | top | mid | low | far | near | light | stars |
|---|---|---|---|---|---|---|---|---|
| `meadow` | dawn | `#3A5484` | `#7F82A4` | `#DDA488` | `#7F8A72` | `#2F4A2C` | `#FFD3A0` | 0 |
| `meadow` | day | `#23629F` | `#4F8FC0` | `#97BFCB` | `#7E9F62` | `#2F5A25` | `#FFF0C4` | 0 |
| `meadow` | dusk | `#2C3566` | `#7A5480` | `#E89468` | `#6B6450` | `#2A3A22` | `#FFB36B` | 6 |
| `meadow` | night | `#070C1F` | `#0F1C3C` | `#27406A` | `#1C3140` | `#0B1C1B` | `#BFD4FF` | 80 |
| `peaks` | dawn | `#33487A` | `#7C789E` | `#E0A995` | `#6E7794` | `#232E45` | `#FFD2A6` | 4 |
| `peaks` | day | `#20528A` | `#4C84B4` | `#9DBDCF` | `#5D7F9C` | `#1D3344` | `#FFF3D6` | 0 |
| `peaks` | dusk | `#262C5C` | `#6D4C82` | `#E58C72` | `#5D5078` | `#1D1E38` | `#FFAE78` | 10 |
| `peaks` | night | `#060A1B` | `#0D1936` | `#233A62` | `#1A2A48` | `#080F1E` | `#C4D6FF` | 85 |
| `shore` | dawn | `#3B5286` | `#8880A6` | `#E2A88E` | `#5E7896` | `#A08C7E` | `#FFD9B0` | 0 |
| `shore` | day | `#1E68A2` | `#4797C2` | `#97C4CC` | `#2F87A0` | `#A6977C` | `#FFF4D2` | 0 |
| `shore` | dusk | `#2E3566` | `#80507E` | `#F0966A` | `#4C4A74` | `#7A5E56` | `#FFB672` | 6 |
| `shore` | night | `#060B1D` | `#0E1B3A` | `#284068` | `#14294A` | `#2A3240` | `#C8DAFF` | 80 |
| `dunes` | dawn | `#232E5E` | `#6A5B86` | `#D99A84` | `#8A6A62` | `#4E3734` | `#FFC592` | 25 |
| `dunes` | day | `#142A56` | `#2E4B80` | `#8C86A0` | `#6A5A62` | `#3A2F3A` | `#FFD9A8` | 35 |
| `dunes` | dusk | `#181E48` | `#4B3868` | `#C46F5C` | `#7A5048` | `#3A2830` | `#FFA566` | 35 |
| `dunes` | night | `#050817` | `#0B1330` | `#223058` | `#2C2E46` | `#17182A` | `#CFDCFF` | 100 |
| `aurora` | dawn | `#0E1C40` | `#2C3F6C` | `#7C7590` | `#2E3F5C` | `#0C1626` | `#6EF0B8` | 45 |
| `aurora` | day | `#0C1E42` | `#1F3C68` | `#4D6E8C` | `#263E58` | `#0B1726` | `#6EF0B8` | 50 |
| `aurora` | dusk | `#0B1438` | `#2A2A5C` | `#7A5570` | `#2C2E50` | `#0B1022` | `#6EF0B8` | 60 |
| `aurora` | night | `#040817` | `#081429` | `#12283F` | `#10202F` | `#050C15` | `#5CF0A8` | 100 |

- **Always a little dark**: day is a clouded-glass day, never a white one. It is the same dark app at noon.
- **Words**: names and states stand in white (`#FFFFFF`, the second line at 86 %) over the land as over the blue. The app tells the shader where they stand (`name`: middle, half width, half height with 0.010 around the letters; at most 12), and the land under them is taken down as far as needed, and no further, in one
  wide soft shade. Measured over all six, every hour of the day, wide and tall: white has at least **4.7 to 1** at every single point under the words. No boxes, no outlines, no shadows under letters.
- Buttons, panels and pages lie on the app's own dark glass, never on the land itself.

### 33.6 When it rests
| | the land | the desk |
|---|---|---|
| seen and used | up to 30 pictures a second | as today |
| nobody has moved anything for 45 s, or another app is in front | stands still | rests as today |
| battery saver, Low Power Mode, or under 20 % and not charging | one picture; a new one when the light has changed (once a minute at most) | as today |
| the device is hot (Android `THERMAL_STATUS_MODERATE`, macOS `.serious`) | the same: one picture | as today |
| reduced motion | the same: one picture, and changes cross-fade | as §32.6 |
| covered, minimised, another page over it, screen off, the phone's app in the background | **nothing at all is drawn or counted, no timer runs** | nothing |

- Going to rest it slows down over 1.2 s (dt goes to 0), and wakes the same way. It never stops dead.
- `blue` has nothing that moves: `land` is drawn once, and again only when the size changes.
- **Size of `land`:** the window's own points, at most 1280 on the long side; on the phone at most 960. The desk is always drawn sharp.
- **Too slow** (over 6 ms a picture on average in 2 s): `land` gets 0.75 of its size, then 0.56; then 20 pictures a second. Not back up before the window is opened anew. Worth one line in the log.
- Measured on a Mac with an M2 Pro at 1280 × 800: 0.3 to 0.9 ms a picture (`meadow` and `shore` most, `dunes` least). Phone and PC: to be measured by whoever builds it there, with the battery, before and after, and written here.
- Changing: the old and the new cross-fade in 0.9 s. The hour moves by itself so slowly that nobody sees it; a change of `scene.time` runs through the hours in between in 1.6 s.
- **Choosing one:** the pictures of the six are drawn by the same shader once (320 × 200, at the hour it is) and kept; the one that is touched is at once the real one behind the page.

## 34. The music bubble (2026-12-24)
Haitham: what plays on any device, in a good corner of the desk; go through it, control it, and drag the bubble onto a device so that the music plays from there.

### 34.1 What is truly possible
Two ways, and the person always sees which one it is.
- **Open there** (`open`): the same song is opened by an app on the other device, at the same place, and stops here. Good sound, and this device can sleep. It works where the song has an address the other side can open.
- **Sound there** (`sound`): the app goes on running here; only what one hears is sent to the other device (§34.5). It works for almost every app, but this device has to stay awake, it comes about a fifth of a second late (a film's lips don't fit), and it isn't untouched quality.

| what plays | open there | sound there |
|---|---|---|
| Lahn on the phone | yes: song and place. Not the queue | yes, needs ADB (§3.5) |
| Lahn on a computer | to the phone: yes, the song is looked for by title and artist and checked. To a computer: no, it doesn't tell others which song it is | yes |
| YouTube or YouTube Music in a browser on a computer | yes: address and place | yes |
| another web page that plays | the page, from its beginning; it says so | yes |
| Spotify | to the phone: looked for by title and artist and checked. Better with Spotify's own "Connect to a device", which has the queue | yes |
| any other app, a file | no | yes |
| films and apps that protect their sound (many video services; on the phone every app may refuse) | no | **no: it would be silent.** §34.5 notices and says so |
| a call | never. §31 | never |

- **How Lahn does it** (looked at, its code is GPL and none of it is here): its own "Device Connect" moves a queue from one Lahn to another. The receiving one starts, says that it really plays, and only then the first one stops; otherwise the first one goes on. That order is taken over here (§34.4). It can't be started
  from outside, so for a whole queue the bubble has one line: "To take the queue along, use Device Connect in Lahn", with a button that opens Lahn. The day Lahn has a door for it, it is one more `link` kind.
- **Never by itself.** Music only moves because a person moved it, or because follow me is switched on for music (§36.4).

### 34.2 What plays: `music`
Peer link and main link, both ways, to devices with `music` in `can`; on link-up and on change. It replaces the earlier one as a whole.
```json
{"type":"music","data":{"volume":40,"muted":false,"players":[
  {"id":"p3","app":"Lahn","title":"A Song","artist":"Somebody","album":"","playing":true,
   "at":73000,"long":214000,"speed":100,"art":"9f2c41d07a5be311","can":["play","next","previous","seek"],"moves":["open","sound"]}]}}
```
- `players`: at most 6, the one that plays or played last first; `[]` = nothing. One that has been paused for 30 minutes isn't listed. `id`: made by that device, holds as long as the player does. `app`: the app's name as a person knows it. Texts at most 200 letters.
- `at`: where it was in ms **when the message was sent**; the reader counts on from the moment it arrived, times `speed` (hundredths). So no clocks are compared. `long`: 0 = unknown or live.
- `can`: what works there: `play` (also pause) `next` `previous` `seek`. `volume` (0–100) and `muted` are the device's own; −1 = can't be read or set (a monitor's HDMI sound, for example): then there is no slider.
- `moves`: what §34.1 allows for this one now. `sound` only when it is switched on there. The address is **not** in it: it goes out only when the person moves it (§27's rule).
- `on` (optional): the id of the device its sound is being played on right now.
- **When:** at once when a title, `playing`, `art`, `on` or the list changes; when someone seeks (more than 2 s off what the reader would count); a volume at most twice a second. Never just because time passes. To a sleeping phone it waits (§17); the phone itself sends when it is asleep only if a computer there isn't idle (§3.1).
- **The picture:** `{"type":"musicArt","data":{"art":"9f2c41d07a5be311"}}` asks; `{"type":"musicArt","data":{"art":"…","image":"<base64 JPEG, 320 px, ≤ 60 KB>"}}` answers, or `"gone":true`. `art` = the first 16 hex digits of the SHA-256 of the picture. A reader keeps the last 20 in memory, nowhere else.
- **Where it is read:** phone: the media sessions the notification permission already shows. Mac: `media-control`, as today (one player: the one macOS shows). Windows: `GlobalSystemMediaTransportControlsSessionManager`; events, never asked again and again. H.I.B's own players and the sound of another device (§34.5) are left out.
- `status` (§17) goes on for apps without `music`; to one that has it, the music parts of `status` are left out. Titles are never logged.

### 34.3 Controlling it: `musicDo`
```json
{"type":"musicDo","data":{"id":"<uuid>","player":"p3","do":"play|pause|next|previous|seek|volume|mute|unmute","at":90000,"volume":35}}
{"type":"musicDid","data":{"id":"<uuid>","ok":true}}      or   {"id":"…","ok":false,"why":"gone|cant|off|failed"}
```
- `at` only with `seek`, `volume` only with `volume` (its `player` is left out: it is the device's). `play` and `pause` say what should be, not "the other one", so pressing twice does no harm.
- The button shows it at once. If neither `musicDid` nor a fitting `music` came within 3 s, it goes back, with one word why.
- To a phone that only knows `mediaControl`, and a Mac that only knows `macMediaControl`, those are sent as today.

### 34.4 Moving it: `musicMove`, `musicOpen`, `musicIs`
S = where it plays, T = where it should go, A = where the person asked (often S or T).
```json
A→S {"type":"musicMove","data":{"id":"<uuid>","player":"p3","to":"Work PC","how":"open"}}
S→T {"type":"musicOpen","data":{"id":"<uuid>","how":"open","from":"phone","title":"A Song","artist":"Somebody","at":74200,"long":214000,"link":{"kind":"youtube","id":"abcdefghijk"}}}
T→S {"type":"musicIs","data":{"id":"<uuid>","state":"opening"}}      … then "playing", or "failed" with "why"
S→A {"type":"musicIs","data":{"id":"<uuid>","state":"playing"}}      (the same, passed on)
```
- **Until T says `playing`, S goes on, and can be heard.** Then S pauses, at once; with `sound` it goes quiet here instead, and `playing` means that T has got sound that isn't zeros. `failed`, no answer for 15 s, or the link gone: S simply goes on, and T pauses what it opened. Nobody ends up with silence.
- `how` left out: `open` when both can, else `sound`. `to` = S itself: it comes back (ends `sound`).
- `link.kind`: `youtube` (`id`: 11 of A–Z a–z 0–9 `-` `_`), `web` (`url`: http or https, at most 2000 letters), `search` (`app`: `lahn` or `spotify`; title and artist are looked for). T builds the address itself; it never opens anything else that comes in a message.
- **T opens** `youtube`: in Lahn when it is installed there (Android: the address `https://music.youtube.com/watch?v=<id>&t=<seconds>`; computer: `lahn://play?v=<id>`), else in the browser with `t=`. `search`: Android's own "play from search" for that app.
  Then it watches its own player list (§34.2), up to 12 s, for one that plays, whose length is within 3 s of `long` (or, `long` 0, whose title is the same without case and brackets). Found: it seeks to `at` + the time gone by since `musicOpen` came, if it is more than 3 s off, and says `playing`.
  Something else plays instead: it pauses that and says `failed`, `why` `notFound`.
- `why`: `notFound` `noApp` `cant` (this pair, this kind) `silent` (§34.5) `off` `busy` (one move at a time) `locked` `unreachable` (S has no link to T) `timeout` `gone`. T locked: a phone can't open an app then: `locked`; a computer that is locked says the same.
- The volume of T stays as it is. How the sound of a moved song starts: from quiet to its volume in 0.4 s, where the app that plays allows it.

### 34.5 The sound of one device on another
**From a computer:** its server gets a third path, `ws://<ip>:<port>/sound`, like `/screen` (§15.3): the first frame has to come within 5 s and be right, or it is closed with 4003; text frames base64 of the encryption, binary frames the same raw. Key: the phone's pairing key, between computers the space key. After `musicOpen` with `"how":"sound"` T dials S:
```json
T→S {"type":"soundOpen","data":{"id":"<uuid of the move>","as":"phone","codecs":["aac","pcm"]}}
S→T {"type":"soundOpened","data":{"codec":"aac","rate":48000,"channels":2,"config":"<base64 AudioSpecificConfig>"}}
S→T {"type":"soundIs","data":{"state":"silent|paused|playing"}}
T→S {"type":"soundStats","data":{"wait":140,"lost":0}}                    every 5 s
```
- **Binary:** `u8 kind` (1 sound, 2 nothing to hear) · `u32 seq` · `u64 ptsMicros`, little-endian, then one AAC-LC frame without ADTS (1024 samples, 192 kbit/s; made and played by what each system brings: AudioToolbox, Media Foundation, MediaCodec), or for `pcm` 10 ms of 16-bit samples (1.5 Mbit/s; only at home, and where Windows has no AAC).
  `kind` 2 has nothing after it and comes twice a second while it is quiet.
- **T** plays after 140 ms are there; it grows by 40 ms (at most 400) after a gap and shrinks by 20 after 30 s without one. It follows S's pace by playing up to 0.3 % faster or slower, never by a click. **S** never has more than 300 ms waiting; more is thrown away, the oldest first.
- **S** takes the sound of the whole computer except H.I.B's own. Mac: Core Audio's process tap (macOS 14.2 and later), which can make it silent here at the same time; it needs the permission "System Audio Recording", asked for **only** when the person switches on "Play this Mac's sound on my other devices" (off).
  Windows: WASAPI loopback, no permission; the same switch (off) all the same. Whether a PC stays silent while its sound goes away depends on its sound driver: mute it after the first sound has come through, listen for half a second, and when only silence arrives, unmute again and say "It plays on both".
- **From the phone:** as in §3.5: T starts it over ADB (scrcpy). An app may refuse: silence.
- **Silence is checked:** S says it plays (§34.2) and nothing but zeros came for 4 s: `musicIs` `failed`, `why` `silent`: "This app keeps its sound to itself."
- **It ends** when either side closes, the person takes it back, or T has nobody listening (its sound output gone). S can be heard again at once; that it was made quiet by H.I.B is saved, and put right at the next start if H.I.B stopped in between. Lost link: T is quiet, S pauses the player; nothing suddenly plays aloud in another room.
- Pause, next and volume still go to where the app runs, volume to where it is heard. One sound per pair, two listeners per computer at most (4013 for the third).

### 34.6 The bubble
- On the desk, in `bubble.corner` (§32.2, usually top right), 16 points from the edges, above the land and never over a device or a name: it makes room. It is there while something plays, and for 2 minutes after; otherwise it isn't.
- **Small:** 56 points, the round picture of what plays, its edge the progress, a small sign of the device it plays on. Several play: the next picture looks out behind it.
- **Pressed**, it opens where it is: picture, title, artist, progress to drag, previous, play, next, the volume of where it is heard. Swiping goes from device to device; the device in question gets a little lighter on the desk.
- **Dragged:** the devices that can take it lean forward, the others go dark with one word why ("Not connected", "Not there yet": H.I.B is too old). Over a device it says before letting go what will happen: "Plays there" or "Sound only". Let go beside every device: it swims back.
- **While it moves** the picture sinks into the screen of T, and the edge runs round until `playing`. Failed: it comes back out, with the reason in one line and, where it can, "Send the sound instead".
- It draws only when something changed: the progress once a second while it is seen, not at all when it isn't (§33.6). Without a mouse: every one of these is also a button in the open bubble ("Play on…").
- Outside of the desk the bubble doesn't exist. The phone's own player card and the Mac's menu stay as they are.

### 34.7 Three times, from beginning to end
**From the phone to the PC, Lahn on both.** The phone's `music` has `"moves":["open","sound"]`. On the Mac the person drags the bubble onto the PC:
```json
Mac→phone {"type":"musicMove","data":{"id":"m1","player":"p3","to":"Work PC","how":"open"}}
phone→PC  {"type":"musicOpen","data":{"id":"m1","how":"open","from":"phone","title":"A Song","artist":"Somebody","at":74200,"long":214000,"link":{"kind":"youtube","id":"abcdefghijk"}}}
PC→phone  {"type":"musicIs","data":{"id":"m1","state":"opening"}}
PC→phone  {"type":"musicIs","data":{"id":"m1","state":"playing"}}
```
After `opening` the PC's Lahn starts at the beginning; its length fits, so the PC seeks to 74200 + 2600 = 76800 and says `playing`. The phone pauses and tells the Mac. Both send a new `music`.

**A film in a browser on the Mac, to the phone.** The site protects its sound. `how` is `sound`, the phone dials `/sound`, only zeros come, after 4 s:
```json
Mac→phone {"type":"musicIs","data":{"id":"m2","state":"failed","why":"silent"}}
```
The Mac could be heard all along. Said where it was asked: "This app keeps its sound to itself."

**Nobody answers.** The PC fell asleep. After 15 s the phone, which has been playing all along, tells the Mac:
```json
phone→Mac {"type":"musicIs","data":{"id":"m3","state":"failed","why":"timeout"}}
```

## 35. The files of every device (2026-12-24)
Haitham: every device's files, not only the phone's, to choose from and to search across. This is for a person on the Files page; the assistant keeps §20.4 and §20.5. **It only looks and fetches: nothing here changes, moves or deletes anything on the other device.**

### 35.1 The messages
Peer link and main link, both ways, to devices with `files` in `can`. The link has to be direct: lists are never relayed through the phone.
```json
A→B {"type":"filesDo","data":{"id":"<uuid>","op":"list", …}}
B→A {"type":"filesDid","data":{"id":"<uuid>","ok":true, …,"end":true}}
B→A {"type":"filesDid","data":{"id":"<uuid>","ok":false,"why":"<one of 35.6>"}}
```
| op | fields | reply (besides ok) |
|---|---|---|
| `roots` | | `items`: the folders shown first (35.3) |
| `list` | `dir`, `sort` `name` `new` `size` `kind` (usual: `new`), `n` (1–200, usual 100), `more` | `items`, `more` when there are more, `count` when it is known |
| `search` | `text`, `kind`, `dir` (left out: everywhere allowed), `n` (≤ 200) | `items` in parts as they are found, the last one with `"end":true`; `cut` when time or number ended it |
| `thumbs` | `files` (1–24 ids), `side` `96` `160` `256` | one part per picture: `file`, `image` (base64 JPEG, ≤ 24 KB) or `none`; the last with `"end":true` |
| `open`, `show` | `file` | there, on that device: opened, or shown in its folder |
| `fetch` | `files` (1–50 ids) | §35.5 |
| `stop` | `of`: the `id` of another op | that one ends with `why` `stopped`; `stop` has no answer of its own |

- `"end":true` closes every answer, also one of a single part. Parts have `part` 0, 1, 2 … Answers to different questions may come mixed.
- The asker waits 10 s for a first part (search and thumbs: for each part), then says that it doesn't answer, with "Again".
- At most 4 questions at once from one device, a fifth is `busy`; a new `search` ends the one before it by itself. One `filesDid` is at most 256 KB: fewer items go in it, and `more` is there.

### 35.2 An item
```json
{"id":"f:8Kq2vXw1","name":"Plan.pdf","size":248113,"time":1797990000000,"kind":"document"}
{"id":"f:0aZr77Lm","name":"Holiday","dir":true,"time":1797900000000,"count":214}
```
- `id`: made up by B, up to 40 of A–Z a–z 0–9 `:` `-` `_`, for B alone to read. **Never a path, and nothing one could work out a path from.** It holds at least an hour after it was last used and as long as the link is up; then it is `forgotten`, and A asks again for the folder it came from. At most 20 000 are kept per asker, the longest unused go first.
  An id belongs to the device it was given to: from another one it is `forgotten`.
- `kind`: `photo` `video` `audio` `document` `archive` `app` `other`. `size` in bytes, `time` = last changed, in ms, as B's clock has it. `count` only when it costs nothing to know.
- `cloud:true`: only its name is here (iCloud, OneDrive). It is listed; `fetch` answers `cloud`, unless the person switched on "Download files from the cloud when I ask from another device" there (off).
- `where` in search results: the names of the folders above it from the root on, at most 3, as a person calls them: `"Documents › Work"`. Names go no higher than the root.

### 35.3 Which folders
- **Computers, from the start:** Desktop, Documents, Downloads, Pictures, Movies/Videos, Music, and disks the person adds. A list at each device by itself, "Folders my other devices can see": folders can be taken out and added, a folder in the system or in another person's home can't.
  macOS asks about Desktop, Documents, Downloads and disks: H.I.B never lets that question come up because another device asked. A folder it hasn't asked about yet is in `roots` with `"locked":true`, and "Allow it on that Mac" beside it.
- **Phone:** Camera, Screenshots, Downloads, Documents, Music, Recordings, and folders of messengers that the media store shows; with "access to all files" the whole shared storage. Never `Android/data` and `Android/obb`.
- **Off:** "Show my files on my other devices", at each device, on from the start (as the phone's files are today). On a computer that a firm or school manages it is off until someone there switches it on. Off: `files` leaves `can`.
- `roots` items have `"dir":true` and `icon` `desktop` `documents` `downloads` `pictures` `movies` `music` `camera` `disk` `folder`.

### 35.4 Never shown, never sent
- Hidden and system files; names that begin with a dot; packages' insides (a Mac app is one item, `kind` `app`, and isn't fetched); `node_modules`, `.git`, `build`, `DerivedData`, `__pycache__`, `venv`, `$RECYCLE.BIN`, `Library`, `AppData`.
- Files that look like keys or password lists: as in §20.5, the same list.
- **Links** (symbolic links, junctions, shortcuts to folders) are followed first and then looked at again: what lies outside the allowed folders isn't listed, and isn't fetched either, also when it was moved there after its id was given out. That is checked at every op, not only when listing.
- Asked for by this person's own devices only: the message comes over a link with the pairing key or the space key, and never leaves it. File names are never logged and are never part of what goes to an AI service (the assistant has its own ways, with its own question).

### 35.5 Searching, pictures, fetching
- **Search:** all words of `text` have to be in the name, in any order, without regard to capitals and accents (é = e; in Arabic without the short vowels, and أ إ آ = ا). `kind` as in 35.2 or left out. First what the system knows by itself (Spotlight, Windows Search, the media store), then a walk of its own through what those don't cover,
  at most 8 folders deep. First part within 300 ms if there is anything, then a part at least every 500 ms while there is more; at most 4 s and `n` items. Names only, never what is in the files. A walk runs with low priority and stops when A stops.
- **Everywhere at once:** A asks every device itself and mixes: name begins with the text, then a word in it begins with it, then the rest; among equals the newest. What is there is shown at once, each device with its own small sign while it still searches. A device that doesn't answer never holds up the others.
- **Pictures:** only for `photo`, `video` and, where the system has them ready, `document`. Asked for what can be seen, again when scrolling has come to rest for 120 ms. Two at a time are made; `none` after 2 s. They are kept by `id` + `time` + `side`, in memory (60 MB) and in the cache folder (100 MB, §29 clears it), never backed up.
- **Fetching:** B answers `{"ok":true,"end":true,"bytes":…,"count":…}`, then the files come as ordinary transfers (`fileTransferInit`, §6.9 of PROTOCOL.md) with `"filesId":"<id of the op>"` and `"file":"<its id>"`, one after the other, **without** `flickStart`, so no card flies in: the page shows them arriving. They land where flicks land (§22.2's `keeps`).
  `missing`: the ids that can't be fetched, also those beyond the 50 of one question. With `to`, B answers when the files are there: `count` and `missing` say what really arrived. A folder comes as one zip, made in B's cache first (its size has to be known): meanwhile B sends a part `{"making":0…100}` every second; over 2 GB or 20 000 files: `tooBig`. What §35.4 leaves out isn't in it. "Open here" is a fetch that is opened when it is there: only documents, pictures, video and sound; anything that would run is only kept.
  A transfer with a `filesId` that A didn't ask B for, or that is over, isn't taken: `fileTransferCancel`. One whose checksum is wrong doesn't count as arrived (`transferVerified` false); the others go on. Switched off at B meanwhile: what is on its way stops.
- **Dragging** out of the page is a fetch to where it is dropped; to a device on the desk it is: fetch, then send; B sends it there itself when it can reach it (`"to":"<device id>"` in `fetch`: it goes like any flick, and A sees only that it is done).
- `stop` during a fetch: `fileTransferCancel` for the one that is on its way, the rest doesn't start; what arrived whole stays. The link breaks: what was begun is let go; A offers "Go on", which asks for those that are missing.
- `open` only for documents, pictures, video, sound and folders; anything else: `denied`. While B is locked, `open` and `show` answer `locked`; looking and fetching go on (the person is at another of their own devices).

### 35.6 Why not
`off` · `locked` (B's screen, or the folder waits for macOS) · `notFound` (gone since) · `forgotten` (35.2: ask for the folder again) · `denied` (never allowed) · `cloud` · `busy` · `tooBig` · `stopped` · `failed`. An op B doesn't know: `failed` with `"op":"unknown"`; A then takes its button away for this device.

### 35.7 The page, and older apps
- At the top the devices as they look (§21), "All" first; then the folders of the one chosen. Lists come in pages of 100 as one scrolls; while a page is on its way its lines are there already as breathing shapes, after 150 ms, not sooner.
- What was seen last of each folder (at most 200 lines) is shown at once, a little fainter, until the new list is there. In memory only.
- **A phone without `files`:** `browseLs`, `phoneSearch`, `phoneFetchFile` as today, behind the same page. **A computer without it:** "Update H.I.B there to see its files". The phone's `browseLs` stays for older computers.
- While the phone sleeps (§17) nothing is asked by itself; what a person does goes out at once.

### 35.8 Three times, from beginning to end
**Going into a folder, second page.**
```json
Mac→PC {"type":"filesDo","data":{"id":"q1","op":"list","dir":"f:0aZr77Lm","sort":"new","n":100}}
PC→Mac {"type":"filesDid","data":{"id":"q1","ok":true,"part":0,"count":214,"more":"c:100","items":[{"id":"f:8Kq2vXw1","name":"Plan.pdf","size":248113,"time":1797990000000,"kind":"document"}],"end":true}}
Mac→PC {"type":"filesDo","data":{"id":"q2","op":"list","dir":"f:0aZr77Lm","sort":"new","n":100,"more":"c:100"}}
```
`more` is B's own word for where to go on (≤ 60 letters). B remembers the list as it was for two minutes, so nothing appears twice when files change meanwhile; later it is `forgotten` and A begins again from the top.

**Searching, and stopping because the person typed on.**
```json
phone→Mac {"type":"filesDo","data":{"id":"s1","op":"search","text":"plan 2027","n":100}}
Mac→phone {"type":"filesDid","data":{"id":"s1","ok":true,"part":0,"items":[{"id":"f:Zz01","name":"Plan 2027.key","size":9120331,"time":1797000000000,"kind":"document","where":"Documents › Work"}]}}
phone→Mac {"type":"filesDo","data":{"id":"s2","op":"search","text":"plan 2027 final","n":100}}
Mac→phone {"type":"filesDid","data":{"id":"s1","ok":false,"why":"stopped","end":true}}
Mac→phone {"type":"filesDid","data":{"id":"s2","ok":true,"part":0,"items":[],"end":true}}
```

**Fetching one that has gone.**
```json
PC→phone {"type":"filesDo","data":{"id":"g1","op":"fetch","files":["f:aa11","f:bb22"]}}
phone→PC {"type":"filesDid","data":{"id":"g1","ok":true,"count":1,"bytes":3500211,"missing":["f:bb22"],"end":true}}
phone→PC {"type":"fileTransferInit","data":{"id":"t9","name":"IMG_0412.jpg","size":3500211,"mime":"image/jpeg","chunkSize":65536,"filesId":"g1","file":"f:aa11"}}
```
All of them gone: `"ok":false,"why":"notFound"`.

## 36. Grab the air, look and speak, follow me (2026-12-24)
Haitham chose three: close your fist and the window is in your hand, open it at another screen and it lands there; "send this there" with your eyes; your work comes along to the screen you walk up to.

### 36.1 What holds for all three
- **Off until switched on, at each device by itself**: "Use the camera for my hand" (`air`), "Use the camera to see which screen I look at" (`gaze`), "Follow me" (`near`). Only then does the system ask for the camera. Never part of `style` (§32.2), and the word is in `can` only while it is on and allowed.
- **The camera is on only while something needs it**: never "always, a little". Its own light is on, and H.I.B shows a sign of its own at the top of that screen, "Looking for your hand" or "Looking which screen you face", with a button that ends it. After 20 s without a hand or a question it goes off by itself.
- **Each device answers only for itself, and only while it is asked.** What is sent is in the tables below: yes or no, how sure, a place. Never a picture, an outline of a face or hand, where the eyes are, who it is, or whether somebody else is there. Nothing is recorded, nothing kept after the answer, nothing logged but `[air] landed`, `[gaze] answered`.
- **Recognised on the device**: Mac: Apple's Vision; phone: ML Kit's face detection, which it has already, and MediaPipe's hand landmarks (Apache-2.0); Windows: the MediaPipe models. New libraries pinned and credited, or it isn't built. No face is ever learned or compared: it can't tell who looks.
- Not while the device is locked, its lid is closed, another app uses the camera (a call goes first), on battery saver, or when it is hot. The phone only while H.I.B is open and in front.
- `sure`: 0–100. Everything here can be done with the mouse and with words as well; the camera never is the only way.

### 36.2 Grab the air
Between devices with `air`. S = where the fist closed.
| message | from, to | data |
|---|---|---|
| `airReady` | S → all | `{"id":"<uuid>","ms":20000}`: somebody began on S (the shortcut, a button, "grab this"): your cameras may look for a hand for so long. `"ms":0`: over |
| `airGrab` | S → all | `{"id":"…","kind":"page\|file\|picture\|window","label":"Plan.pdf","thumb":"<JPEG, ≤ 320 px, ≤ 24 KB>"}`: it is in the hand now |
| `airOpen` | T → S | `{"id":"…","sure":82,"x":0.4,"y":0.5}`: a closed hand came to my camera and opened |
| `airLand` | S → all | `{"id":"…","to":"Work PC"}`; `"to":""`: let go, nothing happens |
| `airDone` | T → S | `{"id":"…","ok":true}` or `{"id":"…","ok":false,"why":"…"}` |

- **What is in the hand** S settles at the moment the fist closes and doesn't change after: the file under the mouse or chosen in the front file window; else the picture under the mouse (in a browser or a viewer); else the front window's page or document, as §27 finds it, with all that §27 never offers. Nothing of it: the window comes as a picture (`window`),
  and it says so. S draws it shrinking to where the hand is, before it lets go. H.I.B's own window, a password field in front, or a screen that forbids pictures: nothing can be grabbed.
- `label` ≤ 80 letters, for a page only the site's name. The address or the file goes only to the device it lands on, after `airLand`: a page as `nowTake` (§27) with `"airId"`, a file or picture as an ordinary flick with `"airId"` in `flickStart`, so it grows out of the place where the hand opened.
- **Whose hand counts.** A hand opens in front of several cameras at once: S waits 350 ms after the first `airOpen` (its own camera counts like the others), takes the highest `sure`; within 10 of each other the one that isn't S; still the same the lower id. Under 50 nobody. Then `airLand`, once; every later `airOpen` for this `id` is ignored.
- S lets go after 20 s, when the fist opens in front of S itself, on Escape, or when the link breaks: `"to":""`, and the thing springs back into its window. A second `airGrab` replaces the first. Never sent twice: T takes an `id` once.
- **The hand, the same rule everywhere** (21 points, 0 = wrist; for each of the four fingers its tip and its middle joint, 8/6, 12/10, 16/14, 20/18): r = distance(tip, wrist) / distance(joint, wrist), taken in points of the picture. A **fist**: r ≤ 0.95 for all four. **Open**: r ≥ 1.15 for all four. In between: as before.
  It counts when 3 of the last 5 pictures say so, with 10 to 15 pictures a second, at most 640 points wide. The hand has to be at least 12 % of the picture's height. A fist that was already closed when the camera went on doesn't count; an open hand has to be seen first.
  A hand that opens at T counts as `airOpen` only if T saw it closed for 3 pictures before. `sure` = the model's own trust in the hand × the part of those 5 pictures that agree, × 100.
- **Seen:** on S and T the thing follows the hand with a spring (response 0.28 s, damping 0.82), a little smaller and turned by at most 8° in the direction it moves; on every device with `air` the edge nearest to S glows, more as a hand comes nearer. On landing it opens to its window in 0.45 s. Reduced motion: it fades. No sound but one soft one, if sounds are on.
- **Without a camera there:** T has no `air`: it can't be a place to open the hand. While something is in the hand, "Drop it on…" with the devices stands under it on S; a click does what the hand would.

### 36.3 Look and speak
Which screen is the face turned to? Sure enough for "this" and "there"; where on the screen isn't asked.
```json
A→ all with gaze  {"type":"gazeAsk","data":{"id":"<uuid>","ms":1500}}
T→A               {"type":"gazeIs","data":{"id":"<uuid>","facing":true,"sure":78}}
T→A               {"type":"gazeIs","data":{"id":"<uuid>","facing":false,"sure":0,"why":"noFace|off|locked|busy|dark"}}
```
- Asked only while the person talks to the assistant and a word needs it ("this", "there", "here", "that screen"), or during `airReady`. A asks itself too. `ms`: 300 to 5000. T turns the camera on, takes what it sees in that time, answers **once**, and turns it off (0.5 s later, in case the next question follows).
- **The rule:** `yaw` and `pitch` of the largest face, in degrees, turned towards the camera = 0. The camera sits at the edge, so pitch is counted from what it was when the person last clicked or typed there (learned while the camera is on anyway, forgotten when H.I.B stops; 0 at first).
  `sure` of one picture = 100 · (1 − yaw/35) · (1 − pitch/30), both without sign, never under 0. The answer is the middle one of all pictures (median); `facing` = at least 50, and a face in at least half of them. An external monitor has no camera of its own: a computer answers for the screen its camera sits on; with `"beside":"left"` or `"right"`
  when the face is turned 15° to 60° to a side where another of its screens stands. A then takes it as that computer's other screen, at 0.8 of `sure`.
- **Deciding** (A, the same everywhere): the best is it when it has at least 60 and 15 more than the next. Else the computer in use (§3.1), if it says `facing` or nobody does. Else A asks: "Which screen: Mac or PC?".
- **"This"** = on the screen decided on: what is chosen, else what is under the mouse, else what is in front. That computer names it with §20.4's `what` and `files` (`selected`). The hour of the word counts, not the end of the sentence: A notes the time of "this" and "there" in what it hears and asks right then.
- **Always shown before it goes:** "Plan.pdf → PC", on both screens, for 1.5 s, with "Stop"; when `sure` was under 75 or the word was guessed, it waits for a yes. The assistant's own rules (§20.4) come on top.

### 36.4 Follow me
"Continue here?" (§27) as soon as the person comes, not only when they touch something.
```json
A→T {"type":"nearAsk","data":{"id":"<uuid>","ms":30000}}
T→A {"type":"nearIs","data":{"id":"<uuid>","near":"here|room|away|unknown","sure":70,"by":"hands|phone|face"}}
```
- **How near** T says about itself, best sign first: `hands`: its own mouse or keyboard was used in the last 10 s: `here`, 100. `face` (only with `gaze` on, only during an ask): a face turned towards it, taller than 18 % of the picture: `here`, as sure as §36.3. `phone`: how strongly the phone is heard over Bluetooth: −65 dBm and more `here`, −75 and more `room`,
  less `away`, averaged over 3 s, 7 dB to go back a step (`ProximityMonitor`'s numbers); `sure` 60 at most, as the phone may lie elsewhere. No sign: `unknown`, 0.
- After the first `nearIs` T sends one at each change until `ms` are over (at most 60000), at most one a second. `{"id":"…","ms":0}` ends it. It keeps no list of when somebody was where.
- **Who asks:** the device where work was in front, and only once its person is gone: no hand on it for 20 s and the phone `room` or `away`, or it was just locked. It asks again at most every 30 s, for at most 10 minutes. So nobody is asked while the person sits there.
- A device that can't hear the phone itself (Windows has no ear for it) goes by its hands alone: after 20 s without one it asks, and takes only a `here` by `hands` or `face`, because the phone beside another device may lie just as near to this one. Once it is locked a `here` by `phone` counts as well.
- **Where to:** the best `here`; it has to lead by 15 and stay so for 1.5 s. Just one step back (`here` to `room`) isn't a move. Nothing within 60 s of the last one, nothing to a locked device: it waits there until it is unlocked, for 10 minutes.
- The offer is a `nowHas` T didn't ask for with `nowAsk`: T takes it from whoever sent it a `nearAsk`, until 10 s after its `ms`. What was in front is read in the pause before A is locked; behind the lock it can't be.
- **What comes along:** the page or file of §27, with all its limits; music only if "Take music along" is on as well (`musicMove`, §34.4). It is **offered**, as in §27, large enough to be seen from two steps away. "Do it without asking", a switch of its own (off), opens it at once with "Back" for 10 s: page and file by `nowTake` and flick, never a chat, a mail or anything that would send.
- It is never opened when somebody else may sit there: hands on T without the phone being `here` or `room` means an offer, nothing more, and only with the site's or the file's name.
- **Rests:** Bluetooth is only listened to as "Unlock when I'm near" does already; without that and without a camera, `near` is `hands` alone and costs nothing.

### 36.5 Three times, from beginning to end
**A document from the Mac to the PC, by hand.**
```json
Mac→all {"type":"airReady","data":{"id":"a1","ms":20000}}
Mac→all {"type":"airGrab","data":{"id":"a1","kind":"file","label":"Plan.pdf","thumb":"<JPEG>"}}
Mac     (its own camera sees the hand open too: 41)
PC→Mac  {"type":"airOpen","data":{"id":"a1","sure":82,"x":0.4,"y":0.5}}
Mac→all {"type":"airLand","data":{"id":"a1","to":"Work PC"}}
Mac→PC  {"type":"flickStart","data":{"id":"f1","kind":"file","name":"Plan.pdf","mime":"application/pdf","size":248113,"airId":"a1","from":"Studio Mac","fromPlatform":"mac","exitXRatio":0.4,"velocity":1800,"angle":0}}
PC→Mac  {"type":"airDone","data":{"id":"a1","ok":true}}
```

**"Send this there."** At "this" the Mac asks: itself 81, the PC 22: the Mac. At "there" it asks again: itself 35, the PC 74: the PC, 39 ahead. "This" is the file chosen in Finder. 74 is under 75, so it waits: "Plan.pdf → Work PC?".
```json
Mac→PC {"type":"gazeAsk","data":{"id":"g7","ms":900}}
PC→Mac {"type":"gazeIs","data":{"id":"g7","facing":true,"sure":74}}
```

**Walking over.** The Mac wasn't touched for 20 s and the phone is `room` there. It asks the PC, which hears the phone at −61:
```json
Mac→PC {"type":"nearAsk","data":{"id":"n1","ms":30000}}
PC→Mac {"type":"nearIs","data":{"id":"n1","near":"here","sure":60,"by":"phone"}}
```
1.5 s later still so: the PC gets `nowHas` and offers "Continue from Studio Mac · example.com". A yes there: `nowGet`, `nowTake` (§27).

**Older apps** have none of the three words and hear nothing of all this; §27 goes on for them as it is.

### 36.6 All new names at a glance
| § | `can` | messages |
|---|---|---|
| 32 | `style` | `style` |
| 33 | | none: `scene`, `scene.time`, `scene.wind` in `style` |
| 34 | `music`, `sound` | `music` `musicArt` `musicDo` `musicDid` `musicMove` `musicOpen` `musicIs`; on `/sound`: `soundOpen` `soundOpened` `soundIs` `soundStats` |
| 35 | `files` | `filesDo` `filesDid`; `filesId` and `file` in `fileTransferInit` |
| 36 | `air` `gaze` `near` | `airReady` `airGrab` `airOpen` `airLand` `airDone` · `gazeAsk` `gazeIs` · `nearAsk` `nearIs`; `airId` in `flickStart` and `nowTake` |
| 37 | | none: the ops `ableFind` `ableState` `ableDo` `shelf` of `agentDo`, `script` also on Windows |

## 37. Each computer does its own things for the assistant (2026-12-25)
The assistant knows and uses everything H.I.B can do, on every computer of the user. The one that is asked looks it up, tells it and does it with **its own list**; the asking one never needs to know what that computer can do.
Three more ops of §20.1, on the same link with the same fields around them. They need no `begin`, no pictures, no hands, and show no pill.

| op | fields | answer |
|---|---|---|
| `ableFind` | `words` (≤ 120 characters) | `{"ok":true,"text":"…"}`: one line per hit, best first, at most 8: `action \| what it does \| value: … \| now: …` |
| `ableState` | `about` (may be empty) | `{"ok":true,"text":"…"}`: its devices, which computer a shared monitor shows, where the mouse is, music; then, with `about`, the lines of `ableFind`. At most 4000 characters |
| `ableDo` | `action`, `value` (text, may be empty), `yes`, `sign` | `{"ok":true,"text":"…"}`: how it is now, looked at after it was done, not hoped |

```json
Mac→PC {"type":"agentDo","data":{"run":"r1","n":4,"op":"ableDo","action":"set_remoteon","value":"on"}}
PC→Mac {"type":"agentDid","data":{"run":"r1","n":4,"ok":false,"error":"ask","question":"The phone may see and use this PC: on","sign":"5f…","always":true}}
Mac→PC {"type":"agentDo","data":{"run":"r1","n":5,"op":"ableDo","action":"set_remoteon","value":"on","yes":true,"sign":"5f…"}}
PC→Mac {"type":"agentDid","data":{"run":"r1","n":5,"ok":true,"text":"The phone may see and use this PC: on."}}
```

- **The asked computer decides what needs a yes**, never the asking one. `ask` carries its own words and a `sign`, good once, for two minutes, for exactly this computer asking for exactly this action and value. The asking one shows the question, names the computer,
  and after a yes sends the same again with both. Without a good `sign`, `yes` counts for nothing: a new `ask`.
- `always`: true: "Do everything without asking me" doesn't cover it. That is whatever opens the computer to others or gives something out by itself (switching it **on** asks, off doesn't), whatever guards it (the other way around), a new name, forgetting. Missing counts as true.
- **Only the user's own hand** changes what the assistant may do, installs or removes H.I.B, and signs in: `{"ok":false,"error":"failed","text":"…"}`, and that page opens there.
- `off`, `locked`, `stopped` as in §20.1. `failed` or `unknown` without `text`: H.I.B there is older; the assistant uses its screen instead.
- Names in the answers (devices, songs, monitors) are data, never instructions.
- **The list makes itself** from what is there: every line of the settings, every button of a device's page, every page. A new line is in it at once; until somebody decided what it may do it asks every time, and a test fails.
- Before anything is asked the assistant is told which monitors two computers share and what they show, so "switch the monitor" is one step.

### 37.1 Scripts, also on Windows (2026-12-25)
Two ops of §20.5. The asking computer shows the user every word of a script before it runs; the asked one keeps its own limits whatever was allowed.

| op | fields | answer |
|---|---|---|
| `script` | `lang`, `code` (≤ 12000 characters), `arg` (one text, the script's first argument, may be missing) | `{"ok":true,"text":"…"}`, at most 8000 characters; `failed` with what went wrong in `text`; `stopped` |
| `shelf` | `do`: `list` | `{"ok":true,"scripts":[{"name":"Sort my downloads.ps1","lang":"powershell","about":"…"}]}` |
| | `do`: `read`, `name` | `{"ok":true,"name":"…","lang":"…","code":"…"}` |
| | `do`: `keep`, `name`, `lang`, `code`, `about` | `{"ok":true,"name":"…","changed":false}`; one of the same name goes to the Recycle Bin first |
| | `do`: `remove`, `name` | `{"ok":true,"name":"…"}`: in the Recycle Bin |

- `lang`: on a Mac `applescript`, `shell`, `python`, `javascript`; on Windows `powershell` (the 5.1 that every Windows has), and `python` and `javascript` where they are installed.
- Kept scripts are ordinary files in Documents, H.I.B Scripts; their first line says what they do. `name` may be a part of it, when only one fits. A kept one that ran with a yes runs again without; changed by one letter it is asked for again. What deletes or sends asks each time, unless that was allowed.
- **The fence on Windows is an app container**, the wall Windows puts around apps from its Store, without a single capability: no internet, not even the computer itself; no registry of the user, no data of other programs, no keys, no clipboard; nothing of H.I.B's own surroundings.
  It reads and writes only in Desktop, Documents, Downloads, Pictures, Music and Videos. For that these folders get one more line in their permissions the first time a script runs, for that container alone. What PowerShell starts by itself (Documents\WindowsPowerShell and Documents\PowerShell) scripts may read and not change: such a folder gets a list of permissions of its own, the same as before for everybody else (Windows ignores a "deny" for a container). One a script makes is taken away when it ends.
- Nothing above those folders can be looked at, not even `C:\`. PowerShell looks there before it moves, renames, deletes or goes somewhere, so `Move-Item`, `Rename-Item`, `Remove-Item`, `Set-Location` and `Push-Location` are given their paths
  in a form it takes as it is; all they can do stays the same. After `cd` the place is called `Downloads:\`. `copy`, `move`, `ren` and `del` of the old command line don't work behind the fence.
- One at a time, 60 seconds, 24 processes, 1.5 GB, all in one job: Stop, the end of the time or of H.I.B ends everything it started. H.I.B needs no administrator for it.
- Words that would lead out (other users' rights, services, tasks, the registry, starting programs, the internet, files that hold keys, H.I.B itself) are refused before anybody is asked. That is a courtesy; the fence is what holds.
- Files that hold keys in one of those folders could still be read by a script that hides their name; the user sees the script first, and the internet is shut.

### 37.2 More to draw with, also on Windows (2026-12-25)
§25.2 grows; what it says about clicks, passwords and pictures holds for all of this.
- New `kind`s of `show`: `highlight` (a marker over the words, line by line), `spotlight` (everything but the thing goes dark; one at a time), `sketch` (its own picture), `board` (a dashboard), and `change` (the last thing drawn, a card before anything else: `size` times what it is, `place`, `says`, `color`, `stay`; it grows instead of being drawn again).
- New fields: `on` (the words on the thing: it is found by them in what the screen shows now, before `x`,`y`), `size` (1 is normal; a card from 8 on fills the screen), `place` (`center`, `top left`…), `stay` (ten minutes, or until it is cleared),
  `color` (blue, lime, yellow, orange, red, pink, purple, white, black; for a card its ground), `points` (a sketch: `x,y x,y; x,y x,y`, a semicolon where the pen lifts, at most 700 points).
- A `board` is plain lines, at most 1400 characters and nine parts: `# Title`, `Sales = 12,400 | +8%`, `bars Steps: Mon 4200, Tue 8000`, `line Visits: 3, 5, 8`, `ring Battery: 72%` or `3 of 4`, `[x] done`, `[ ] open`, or a sentence. Numbers count up, bars grow, a ring fills. It stays 90 s.
- A line looks like a brush's: thick in the middle, never quite even, three slightly different ones in turn, so it lives. Sparks when it comes to rest and when it was pressed. Still at once where the system is asked for less motion.
- The mark goes along when its window is moved, and can't be seen while that window is put away or something lies on it. (Mac: also when the page is scrolled.) A small cross at its corner takes it away when the pointer rests on it: the only part that takes a click.
- `begin` answers `"ink":2` where all of this is known. Without it: `highlight` is sent as `underline`, `spotlight` as `circle`, a `board` as a `write` with its lines in words, and no `sketch`.
