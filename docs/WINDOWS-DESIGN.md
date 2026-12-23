# The desk on Windows: the plan

**The same desk as on the Mac, with this PC in the middle of it.** What it is and its rules: `docs/hib/DESK.md` in the Mac app. Where each
feature goes: [WINDOWS-FEATURES.md](WINDOWS-FEATURES.md). Built on branch `desk` as 2.0.0; this page now says how it is.

## Pages
- **Desk.** The phone nearest, This PC as the hub with its own monitors and its case or laptop, the other computers where Arrange screens has
  them. Names above, the ask bar and Add a device below.
- **A device.** It stands on the left, its page is on the right: *Controls | Settings*. The page takes 52 % (at most 800), ends where its content ends and is centred on the device. The phone is seen straight on, so its clock, apps
  and music lie on its glass. One main button; tiles; then a list of switches.
- **Notifications** beside the phone. **Apps, Files, Assistant, Settings** wide over the dimmed desk.
- **Settings**: nine pages always in sight, search on top. All rows come from one list (`SettingsCatalog.cs`), as on the Mac; search reads the same list.
- Narrow windows (under 1120): the bar shows only the chosen page's name. Smallest window 820 × 540, smaller only where the monitor itself is (`WindowFit.cs`: it opens where it was, always inside a monitor's room for programs), very wide ones use up to 2.1 times their height. From 1050 high and 2000 wide everything written and
  pressed grows with the window (`DeskLayout.Zoom`): 1.35 times at 5120 × 1440, at most 1.6. A 1440 or 1920 window stays as it is.
- Colours, sizes and words are the Mac's. "This PC", Ctrl and Win instead of "This Mac", ⌃ and ⌘. The parts are Avalonia's, restyled in `App.axaml`; no new
  packages.
- The old page names (`devices`, `alerts`, `agent`, `pair` …) used by the tray and pop-ups keep working and lead to the new places.

## The devices in 3D
One format and one look for the phone app and Windows. The Mac makes the bodies (`airsync-android/tools/bodies`), 3 MB in all.

| From airsync-android (`desk/`) | Here (`src/HIB/Desk/`, controls in `Views/Desk/`) |
|---|---|
| `assets/bodies/*.hib`, `*.png` | `Assets/bodies/`, copied by `tools/bodies.sh`, which writes down the commit it took them from |
| `assets/shaders/` | the same files; only the first line differs between OpenGL ES and desktop OpenGL |
| `BodyModel.kt`, `BodySpec.kt`, `DeskMath.kt` | `BodyModel.cs`, `BodySpec.cs`, `DeskMath.cs`, one to one |
| `DeskRenderer.kt` | `DeskRenderer.cs`: takes OpenGL functions, a size and a frame; knows nothing of Avalonia |
| `DeskEgl.kt` | not needed: `DeskView.cs`, an `OpenGlControlBase` (OpenGL ES 3 through ANGLE on Windows). Ordinary controls can lie over it |
| `DeskLayout.kt` (rows, for a phone's shape) | our own, from the Mac's `DeskScene.swift` (place, arrange, view), because the window is wide |

Differences from the phone's renderer:
- Points are handed over as four numbers, not three. They are stored padded to four, and Direct3D has no three-part form of these types.
- Smooth edges: draw into our own 2× multisampled target, bring it together in our own texture, then draw that. The control's own target
  has no multisampling, and copying straight into it needs the exact same pixel format.
- Several monitors for one computer, and a curved one bent by its real radius (`stretch` in the shader does this already).
- `GlInterface` lacks some calls; those come through `GetProcAddress`.

**Where things stand.** One row with the phones in front, or two rows, whichever shows everything larger. Names are at least 12 apart and never on another
device's glass; the room for them is worked out together with the camera's distance.

**When it draws.** Only on request. 30 a second for its own life; every screen refresh while the mouse pulls, the camera moves or something flies. Nothing when the
window is minimised or a full-screen app (a game) is in front of it. With the game on another monitor the last picture stays, and only a change on the desk makes one more (looked at every
three seconds). Pop-ups wait then too, except calls (Settings › Messages › Quiet while I play). It stands still when a wide page covers it, the window isn't the active one, after 45 s without the mouse, or when Windows' "Animation effects" is off. A hidden window gives
its graphics memory back.

**How sharp.** The picture that stays is drawn with every pixel of the window, and then the working memory goes back. So is its own quiet life if the card takes at most
12 ms for it. While something moves it's at most 2.5 million pixels, stretched.

**On an OLED monitor** (`ScreenCare.cs`, by the monitor's name) the window dims to a third after 4 minutes without mouse or keyboard and almost to black after 15; the first move
brings it back at once. The names and the bar go around a square of two pixels, one step every three minutes.

**Without OpenGL** (old driver, some remote sessions): a still desk (`StillDesk`). For every body there's a finished picture (`Assets/still`, 140 KB, made by the same renderer
with `Make_the_stills`); Skia puts the wallpaper on its screen and the names above it. It can also be chosen: Settings › General › Move the desk in 3D. Everything can still be pressed and dropped on. The app never fails to open because of the desk.
What leads to it (`DeskHealth.cs`): no OpenGL ES 3, a renderer whose name says software, any OpenGL error after a picture, five pictures in a row over 40 ms (measured for the
first sixty, then every thirtieth), a second graphics reset within ten minutes (the first one makes the desk again), and a start that ended before its first picture
(`desk-start.txt`; 3D gets one more chance, then waits for an update or the switch in Settings; the file also keeps
what Setup was sure of, and Settings say which it was). Slow pictures, or no
OpenGL within 2.5 s, can be a false alarm: 3D is tried again when the window opens ten minutes later or more, and stays off after the third time. After the others it isn't tried
again until H.I.B starts anew. Either way one line on the desk says so, with "Try again" (`DeskSurfaces`, `SecondChances`). The log names the card.

**When something unexpected happens** (`Crash.cs`): it's in `hib.log`, a small plain window says what to do and the app goes on; if it can't, Windows' own box says so and offers to
start again. **`HIB.exe --check [file]`** builds every page and draws one 3D picture in a window nobody sees, compares it with `Assets/check.png` and ends with 0 "ok", 2 "works, with
still pictures: why" (the processor draws, or the driver ended the check), 3 "works, but 3D couldn't be tried out: why" (never drew, came out wrong, took too long: a hint, no
verdict) or 1 and the reason. Only errors of a
page, of the window or that end the app count, not a task in the background; slow (45 s) is 3, not 1. It opens no port and touches no settings.

**Setup** runs the new file's `--check` before it closes or replaces anything: 1 changes nothing and says why, 2 installs it with the still desk, 3 lets the real
window try (`desk-start.txt` protects that); its last page says so. After 1 there is "Install anyway", as long as the old one can be kept;
if there was no room for that after another answer, the last page says there is no way back. A quiet install never insists. The old `HIB.exe` stays in
`before\`, and Start › "Go back to the H.I.B from before" is a plain shortcut to its own
`--install`. 2.0.0 takes that entry away when it is uninstalled; 1.13.0 doesn't know it and leaves it behind, leading nowhere. What `%APPDATA%\HIB` held is
copied to `before\data`, without received files and icons. If copying stops halfway the old one goes back. A quiet install leaves the desktop shortcut as
it is. `publish-release.sh` moves the last release to `dist/older/<version>`.

## Steps
1. `BodyModel`, `BodySpec`, maths, renderer, and pictures of every body off-screen. 2. The desk: layout, camera, hit test, names, spin, drop, life.
3. Bar, pages, device pages, the bottom line. 4. Settings from the catalogue, with search and rows 132–134. 5. Tailscale ask, off the desk, phone colour.
6. The other windows in the new look. 7. Pictures, fix, repeat; then 2.0.0. The live voice assistant (N12) is a separate stage after that.

Each step leaves an app that works, committed locally. Nothing is pushed or released without Haitham's yes.

## Risks

| Risk | What we do |
|---|---|
| The phone's renderer still changes | Copy it only when that branch is done; the script makes taking it again one step; a test fails when the copied files and the noted commit differ |
| ANGLE on a real graphics card can't be tried on this Mac | Checked: all four shaders compile and link here in an off-screen OpenGL 4.1 context with only the first line changed. Still open: ANGLE itself, on JARVIS. Its log line names the card, and any OpenGL error switches to the still desk |
| Drawing in software when there is no graphics card eats the processor | Done: still desk for a software renderer or five frames in a row over 40 ms |
| The graphics card is reset (sleep, driver update) | Done: made again once; a second reset within ten minutes means the still desk |
| Heavy on a 5120 × 1440 screen | At most 2.5 million pixels, stretched, while something moves; every pixel once it stands still (`Sharpness`) |
| Something gets lost in the move | Every numbered row has a test that finds it by its words and presses it |
| A game or full-screen app suffers | Nothing is drawn while one is in front, on whichever monitor |
| Settings and pairings | The files don't change: `hib-desktop.json`, `roam.json`, `settings.json`. New choices get their own file, so going back to 1.13.0 works |
| `hib-desktop.json` can't be read (open elsewhere, a power cut) | Waited for (2 s), then `hib-desktop.last.json`, then, if the file is broken or gone, the one in `before\data` (`SafeFile.cs`). With none of them H.I.B asks: until then nothing is saved and nothing connects, and no new key is made. `features.json` is kept the same way |
| An adb server somebody else started asks a wireless phone for a sign of life every second (SPACE.md §17) | Once per run, before the first wireless connect, H.I.B reads whether it has `ADB_TCP_KEEPALIVE_INTERVAL` (`AdbServer.cs`, from its environment). Without it, or if that can't be known, it's started anew, but only when nobody is connected to it or works through it; else it stays and the log says so. The same look guards every other `kill-server` |
| `look` missing (older H.I.B on the other side) | A plain laptop or monitor in the right proportions from its screens |

## Tests
- **Before the first line and after each step:** all tests of today (HIB.FakePhone and HIB.Features.Tests).
- **New, without a window:** reading bodies (also broken files), which body a `look` gets (S26 Ultra, a G9 at 3413 × 960, a laptop, nothing known), layout
  and hit test, what's drawn when and when not, Tailscale's answer, off the desk and back, catalogue against the feature list, search by everyday words.
- **Pictures:** the renderer draws off-screen on this Mac through its own OpenGL; the headless window shows that picture under the real controls. Every page at
  1100 × 720, 1440 × 900 and 2560 × 1080, with made-up devices, next to the Mac's pictures. Fix and repeat until each is clearly good.
- **Without OpenGL:** the same pages with the still desk.
- **Build:** a win-x64 publish and the installer; the file starts with the right things inside (bodies, tools). It can't be run here.
- **Only on a real PC (JARVIS):** ANGLE, smoothness, memory, dragging files in, sleep and wake, two screens with different scaling, the shape and name of the G9.
- Nothing raises a macOS prompt, takes over the mouse or records the screen.
