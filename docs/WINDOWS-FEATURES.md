# H.I.B for Windows: every feature and its place

Taken from the code of 1.13.0 (branch `assistant-camera`, 28131d9) on 23 December 2026, before the desk was built. Nothing in this list
may be lost: a row is ticked (✓) only when its feature is in its new place. New features are at the end (N1–N12).

**State, 23 December 2026 (2.1.0, branch `desk`): all 134 rows are in.** `DeskFeatureTests` goes to each place and looks for the row there;
`DeskPressTests` presses every button on every page. Rows 115–131 live outside the window and weren't changed, except for their colours and plainer words.
What a real phone or a real Windows PC does with it can't be tried on a Mac: see "Only on a real PC" in [WINDOWS-DESIGN.md](WINDOWS-DESIGN.md).

**The places** (the same as on the Mac, `docs/hib/DESK.md` there):

| Short | Place |
|---|---|
| **Desk** | The 3D desk, with each device's name above it, the ask bar and Add a device |
| **Phone** / **Computer** / **This PC** | That device's page: *Controls*, or *Settings* (its own settings together) |
| **On the glass** | On the phone's own screen, drawn flat over it while you're at its page |
| **Bar** | Always on top: Desk, Notifications, Apps, Files, Assistant, Settings |
| **Settings** › page | Nine pages, all in sight, with search: General, Phone connection, Messages and calls, Screen and camera, Files and clipboard, Mouse and monitor, Sound, Find and lock, Assistant |
| **Outside** | Not in the window: tray, pop-ups, Flick cards, shelf, pills, Explorer. These stay as they are |

The Mac's tenth page, Automations, is left out until Windows can run them (row 116).

## Today's window

| # | Today | New place |
|---|---|---|
| 1 ✓ | Tab pill: Notifications (with the number of new ones), Apps, Devices, Settings | Bar; Devices becomes Desk |
| 2 ✓ | Left column: Linked Galaxy, name, connection mark | Desk (name and dot); Phone (head of its page) |
| 3 ✓ | Small marks for other computers online | Desk: they stand there |
| 4 ✓ | Drop files anywhere in the window: they go to the phone | Same. On the desk they go to the device they're dropped on, else to the phone |
| 5 ✓ | Close hides to the tray; the window is dragged by its top strip | Same |
| 6 ✓ | First start without a phone: the pairing page | Desk with only This PC on it, and Add a device open |
| 7 ✓ | Version at the foot of Settings | Settings › General, About |

## The phone

| # | Today | New place |
|---|---|---|
| 8 ✓ | Phone picture with its wallpaper; album art while music plays | Desk and Phone: the real phone in 3D, its wallpaper on its screen; album art in the music card |
| 9 ✓ | Big clock on it | On the glass |
| 10 ✓ | Connection pill: name, link, wireless debugging line | Phone, head |
| 11 ✓ | Reconnect, Disconnect | Phone › Controls: Look for it again; Disconnect (last tile); Settings › Phone connection |
| 12 ✓ | ADB button (connect or disconnect) | Phone › Controls: Connect its screen (main button while it isn't); Settings › Phone connection |
| 13 ✓ | Recent apps on the picture | On the glass |
| 14 ✓ | Take a picture (and stop) | Phone › Controls |
| 15 ✓ | Send a file… | Phone › Controls |
| 16 ✓ | Files | Phone › Controls: Its files; Bar: Files |
| 17 ✓ | Mute the phone's notifications here | Phone › Controls: Show its notifications on this PC |
| 18 ✓ | Send this PC's clipboard | Phone › Controls: Send clipboard |
| 19 ✓ | Music card: title, artist, progress, times, previous, play, next; show or hide it | On the glass. Always there while music plays, so hiding it is no longer needed |
| 20 ✓ | Battery level, charging | Desk (beside the name); Phone, head; tray tip |
| 21 ✓ | Phone volume, mute | Phone › Controls: Phone volume; on the glass |
| 22 ✓ | Mirror (with its state while starting) | Phone › Controls: Open its screen, the main button once it's connected |
| 23 ✓ | Mirror menu: open an app, play phone audio here, close mirror windows, mirroring settings | Bar: Apps, or Phone › Controls: Open an app; Play its sound here; Close its windows; Phone › Settings |
| 24 ✓ | Desktop mode, and its menu | Phone › Controls: Desktop mode, second button |
| 25 ✓ | Ring, stop ringing | Phone › Controls: Ring phone; tray; Settings › Find and lock |

## Other computers (Devices today)

| # | Today | New place |
|---|---|---|
| 26 ✓ | Card: name, model, Connected / In use / Offline, battery, playing | Desk (name and dot); Computer, head |
| 27 ✓ | Route: Wi-Fi, through phone, Tailscale | Computer, head |
| 28 ✓ | Drop files on a card | Drop them on the device on the desk, or anywhere on its page |
| 29 ✓ | Send files… | Computer › Controls |
| 30 ✓ | Send clipboard | Computer › Controls |
| 31 ✓ | Progress, "It landed on …", what went wrong | Desk (beside the name); Computer, head |
| 32 ✓ | Mouse & keyboard: on or off | Computer › Controls: Share mouse and keyboard |
| 33 ✓ | Its side: ← Left, Right →, Arrange, and what the phone's aims say | Computer › Settings: Which side it's on, Where it stands; Computer › Controls: Arrange screens |
| 34 ✓ | ⌘ works as Ctrl | Computer › Settings |
| 35 ✓ | Pointer speed | Computer › Controls: Mouse speed there |
| 36 ✓ | Scroll speed, natural scrolling | Computer › Settings: Scroll speed there, Turn the wheel around there |
| 37 ✓ | Roam's state, the game running there, administrator windows note | Computer, head (when it's about now) and Settings (the note) |
| 38 ✓ | Latency, with the slow Wi-Fi tip | Computer › Settings: Connection |
| 39 ✓ | Get log | Computer › Settings: Connection |
| 40 ✓ | Shared monitor: which computer it shows, Show this PC, Show the other, its shortcut, status, hint, Choose input | Desk: the button on the monitor; Computer and This PC › Controls |
| 41 ✓ | Offline hint | Computer, head |
| 42 ✓ | This PC: name, status | Desk; This PC, head |
| 43 ✓ | Play here / stop | This PC › Controls: Play phone sound here; Settings › Sound |
| 44 ✓ | "Playing on …" with Play here | Computer, head and Controls: Play the phone's sound here |
| 45 ✓ | Several phones or tablets in the space | Desk: each stands there. The paired phone is the nearest |

## Arrange screens (its own window)

| # | Today | New place |
|---|---|---|
| 46 ✓ | Every display at true size; drag a computer; edges snap within 4 cm | Same window in the new look. From This PC, Computer, Settings › Mouse and monitor |
| 47 ✓ | Glowing lines where the mouse crosses; amber for one that touches nothing | Same |
| 48 ✓ | Shared monitor chip: shows whom, switch, menu, which input each computer uses | Same |
| 49 ✓ | Phones at the side, with battery | Same |
| 50 ✓ | Done, Cancel, Enter, Esc; opens by itself when a computer joins ("… just joined") | Same |
| 51 ✓ | "Update H.I.B there to use this" | Same |

## Notifications

| # | Today | New place |
|---|---|---|
| 52 ✓ | Cards with app icon, time, text, progress; empty page | Bar: Notifications, beside the phone |
| 53 ✓ | Grouped by app or one list, show more; the number of them | Same; the switch also in Settings › Messages and calls |
| 54 ✓ | Reply, the notification's own buttons, open | Same |
| 55 ✓ | Hide here, dismiss on the phone, clear all, mute this app | Same |
| 56 ✓ | Pop-ups: on or off, silent ones too, seconds they stay | Settings › Messages and calls |
| 57 ✓ | Call pop-up: on or off | Settings › Messages and calls |

## Apps

| # | Today | New place |
|---|---|---|
| 58 ✓ | The phone's apps, search, Enter opens the first, clear | Bar: Apps |
| 59 ✓ | Open in a window; mute or unmute its notifications; muted mark | Same |
| 60 ✓ | Empty page, no match | Same |

## Files and clipboard

| # | Today | New place |
|---|---|---|
| 61 ✓ | Send to: pick a device, Choose files… | Bar: Files › Send files; at a device: Send files there |
| 62 ✓ | Received: transfers under way, files; open, show in folder, drag out, open folder | Bar: Files: what comes shows at the bottom, then among the newest and in This PC › Downloads |
| 63 ✓ | Search phone: photos, files, apps, contacts; results with small pictures, download, open, show in folder | Settings › General: Search phone; photos and files also in Bar: Files |
| 64 ✓ | Clipboard with the phone: on or off, pictures too | Settings › Files and clipboard; This PC › Controls (on or off) |
| 65 ✓ | Type something and put it on the phone's clipboard | Settings › Files and clipboard: Clipboard history |
| 66 ✓ | Clipboard history: copy again, clear, direction and time | Same page |
| 67 ✓ | Clipboard with other computers, last copy wins | Outside (nothing to press) |
| 68 ✓ | Where received files are saved | Settings › Files and clipboard: Where files land |
| 69 ✓ | Open flicked links automatically | Settings › Files and clipboard |
| 70 ✓ | Flick shelf at the top edge: on or off | Settings › Files and clipboard: Show my devices when I drag a file |
| 71 ✓ | Teach my screens, cancel, forget, status | Settings › Files and clipboard: Flick |
| 72 ✓ | What Flick is and what a landed card can do | Same page |

## Screen, camera, sound

| # | Today | New place |
|---|---|---|
| 73 ✓ | Tools missing, check again | Settings › Screen and camera: Something is missing, Check again; Connection details |
| 74 ✓ | Wireless debugging: state, connect, disconnect, keep connected | Settings › Phone connection |
| 75 ✓ | Set up mirroring: three steps, QR or 6-digit code, reads the phone's own state | Its own window, new look. From Phone, Settings › Phone connection, and pop-ups |
| 76 ✓ | ADB console | Settings › Phone connection: Connection details › What it did, line by line |
| 77 ✓ | Play phone audio here; keep playing on the phone too | Phone › Controls: Play its sound here; Settings › Sound |
| 78 ✓ | Phone as webcam by USB: start, stop, check again, the steps | Settings › Screen and camera: Webcam |
| 79 ✓ | Wireless camera window: camera, size, frame rate, rotate, microphone, borderless, on top, list cameras | Phone › Controls: Live camera; its choices on Webcam |
| 80 ✓ | Virtual camera steps, Open OBS | Webcam |

## Calls

| # | Today | New place |
|---|---|---|
| 81 ✓ | Dial a number or a contact; search contacts | Settings › Messages and calls: Calls; Phone › Controls: Call someone |
| 82 ✓ | Answer here, Answer, Decline, End call | Calls (while there is one); the call pop-up |
| 83 ✓ | Hear the call here, by itself or now; what it's doing | Calls; Settings › Messages and calls |
| 84 ✓ | How talking works, Phone Link hint | Calls |

## Find My

| # | Today | New place |
|---|---|---|
| 85 ✓ | Ring, locate, lock the phone | Settings › Find and lock; Phone › Controls: Find on map |
| 86 ✓ | Last known place, Open in Maps | Find on map |
| 87 ✓ | Show a message on the phone | Find on map |
| 88 ✓ | Internet relay: state, Test relay | Settings › Find and lock |
| 89 ✓ | The phone rings this PC, Stop | Outside |

## Phone remote

| # | Today | New place |
|---|---|---|
| 90 ✓ | Allow viewing and control; who is viewing, Stop | Settings › Mouse and monitor: Control this PC from the phone; This PC › Controls |
| 91 ✓ | Unlock from phone (what's possible), stay reachable when locked | Same page |
| 92 ✓ | Tailscale: how and whether it's on | Same page; also N3 |

## Assistant

| # | Today | New place |
|---|---|---|
| 93 ✓ | Ask, Stop, what it does now; talking with it | Bar: Assistant, at the bottom; Desk: the ask bar |
| 94 ✓ | Steps with a picture after each | Bar: Assistant, under the last answer: "What it did"; while it works its last picture. Memory, rules and routines: Memory |
| 95 ✓ | Its questions (answer, skip) and approvals | Assistant; a line at the bottom of every page |
| 96 ✓ | Gemini or Claude, model, own model name | Assistant: Key and voice; Settings › Assistant |
| 97 ✓ | Key: save, test, remove, where to get one (kept with DPAPI) | Assistant: Key and voice; Settings › Assistant |
| 98 ✓ | It uses the phone, this PC, and the other computers | Same |
| 99 ✓ | Let my assistant use this computer | Settings › Assistant |
| 100 ✓ | What it can't use now (wireless debugging off, no key) | Assistant: said there, with Add a key and Connect it; Phone › Controls: Connect its screen |

## This PC

| # | Today | New place |
|---|---|---|
| 101 ✓ | Install on this PC; where it's installed; uninstall | Settings › General |
| 102 ✓ | Name, rename, the "scan again" note | Settings › General; This PC › Settings |
| 103 ✓ | Start with Windows, start hidden, keep running in the tray | Settings › General |
| 104 ✓ | Let the phone find this PC | Settings › Phone connection |
| 105 ✓ | Game mode, lock together | Settings › Mouse and monitor: Games keep the mouse, Lock them together |
| 106 ✓ | Switch the monitor when I move to a computer with no screen | Settings › Mouse and monitor; This PC › Controls |
| 107 ✓ | Shortcuts: lock, jump left / right / up / down, switch the monitor; change, reset, reset all, clashes | Settings › General: Keyboard shortcuts; also from Mouse and monitor |
| 108 ✓ | H.I.B's data folder, Open | Settings › General |
| 109 ✓ | Diagnostics log | Settings › General: Log |
| 110 ✓ | About: maker, version, platform | Settings › General |

## Pairing

| # | Today | New place |
|---|---|---|
| 111 ✓ | QR code, copy the code, refresh, state, name and port | Desk: Add a device; Settings › Phone connection: Add a phone |
| 112 ✓ | Phones nearby, Connect; how to pair | Same page |
| 113 ✓ | Advanced: addresses, ask phone to connect, code text, allow through firewall | Same page, "If it doesn't work" |
| 114 ✓ | New pairing key, with its question | Same page, "If it doesn't work": Start over with a new code |

## Outside the window (nothing moves)

| # | Feature |
|---|---|
| 115 ✓ | Tray: Open, Take a picture, Send file to each device, Ring, Monitor: show …, Mirror, Camera, Hear call, Calls, Assistant, Pair, Quit; the phone and its battery in the tip |
| 116 ✓ | Automations asked for from the phone are answered with "aren't available on Windows yet" |
| 117 ✓ | Pop-ups: notifications with reply and buttons, calls, missed calls, files, picture, login code, port busy, mirroring's progress and real reasons |
| 118 ✓ | Flick cards: flight, landing, drag out, click to open, right-click menu; links and text |
| 119 ✓ | Flick stacks: fan out, gather, copy all, show in folder, remove one |
| 120 ✓ | Flick lands on the screen the phone points at; its light; "Point your phone here" |
| 121 ✓ | Flick shelf at the top edge, click a device to choose files; hidden over full-screen apps |
| 122 ✓ | Explorer › Send to › H.I.B – each device; waits for one that isn't linked yet |
| 123 ✓ | One mouse and keyboard: edge glow, name pill, lock, game push, "on this side now · Undo" |
| 124 ✓ | Drag files across the edge, with the card under the cursor |
| 125 ✓ | Desk Deck and media keys from the phone: lock, screen saver, play, next, previous, volume, brightness, screenshot, all windows, show desktop, microphone, phone audio, open an app; processor, memory, battery and network figures |
| 126 ✓ | Phone remote's picture, touchpad and keyboard, with its "Controlled from …" pill |
| 127 ✓ | "Your assistant is using this computer" pill with Stop |
| 128 ✓ | Login codes copied for you, clipboard put back afterwards |
| 129 ✓ | Setup and uninstall window; quiet switches |
| 130 ✓ | Finding each other: mDNS, beacons, through the phone, Tailscale; wireless debugging kept connected; the phone's copies noticed |
| 131 ✓ | This PC tells what it looks like (`look`, SPACE.md §21) and keeps the others' looks |

## Settings that exist but have no switch today

They work and are stored, but can't be reached in 1.13.0. They get one, on the detailed page named here.

| # | Setting | New place |
|---|---|---|
| 132 ✓ | Copy login codes for me (on); put the clipboard back after (on) | Settings › Messages and calls |
| 133 ✓ | Mirroring: sharpness (1200), data rate (4 Mbit/s), always on top, keep the phone awake, turn its screen off, without sound, fixed window place, keep the open app, direct keys, desktop mode's scale (192) | Settings › Screen and camera: Picture quality and windows |
| 134 ✓ | Wireless debugging: use the cable when it's plugged in, which cable, look for its port by itself, restart adb before connecting | Settings › Phone connection: Use the cable when it's plugged in, Which phone on the cable; under "If its screen won't connect": Look for it on the network, Start fresh each time |

## New

| # | Feature | Place |
|---|---|---|
| N1 ✓ | The 3D desk: his devices built from what they say about themselves; This PC with its own monitors and its case or laptop | Desk |
| N2 ✓ | Spin a device by hand | Desk, device pages |
| N3 ✓ | Reach every device from anywhere: asks once per device to put Tailscale on it | Desk; device pages |
| N4 ✓ | Take a computer off the desk, bring it back; ones not seen for 21 days hide by themselves | Computer › Settings; Settings › Mouse and monitor |
| N5 ✓ | The phone's colour | Phone › Settings |
| N6 ✓ | Search in Settings: every row above, by the words people use | Settings |
| N7 ✓ | Ask bar on the desk | Desk |
| N8 ✓ | One line at the bottom that says what's going on, with the one step that fixes it | Everywhere |
| N9 ✓ | Came from it lately, arrived here lately | Device pages |
| N10 ✓ | Move mouse there | Computer › Controls |
| N11 ✓ | Keep my mouse on this PC, as a switch (a shortcut today) | This PC › Controls |
| N12 ✓ | Talk with the assistant: press the light, mute, it leaves by itself and counts the last seconds. Calling it by its name is not in | Assistant, at the bottom; Key and voice |
| N13 ✓ | A newer H.I.B is told, once a day at most, and loaded only on Update, checked against the release's checksums (`Services/Updates.cs`) | Settings › General, Desk |
| N14 ✓ | Living landscapes behind the desk, with the light of the hour and wind | Your desk (from the desk; Settings › General: How the desk looks) |
| N15 ✓ | Devices put anywhere on the desk, hidden, and how each one acts; the same on all devices | Your desk |
| N16 ✓ | The music of every device: control it, pull it onto another one | Desk: the cover in the corner |
| N17 ✓ | This PC's sound on another device | Desk: the cover; Settings › Sound: Play this PC's sound on my other devices |
| N18 ✓ | The last ten conversations, on this PC only | Assistant, at the side |
| N19 ✓ | What it remembers: read, put right, forget | Assistant: Memory; Settings › Assistant: What it remembers |
| N20 ✓ | Follow me: the page he left is offered where he sits down; the music too if he wants | Settings › General: Follow me, Take music along |

## On the Mac, not on Windows

Not promised by the desk, so nobody looks for them: Automations, Quick Share, the phone as a drive, the phone's fingerprint, Spotify speaker,
lock when I walk away, summaries, history (Rewind), phone apps in the Dock, the phone's screen inside its picture, "People" (who mom is).
