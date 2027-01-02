# Project RichEMU: design

## Intent
One Windows app that holds a person's NES, SNES, N64, PSP and Genesis games and feels like a console: pick a game with the controller, or double-click its desktop icon and be playing fullscreen.

## Goals
- All five systems in one app, with one library, one set of controls and one RetroAchievements login.
- Full 8BitDo Ultimate 2C Wired support, including mapping and remapping.
- Automatic names, artwork, icons and other metadata.
- Desktop shortcuts that go straight to the game, fullscreen.

## Non-goals
- Finding or downloading games or BIOS files.
- Play over the internet (playing together nearby was added on 2027-01-02, see below); systems not listed under Engines.

## Anti-goals
- A crash in a game must never take down the library or lose a save.
- Never claim a game works when it has not been run.

## Approaches
1. **libretro engines for everything.** Good compatibility; rejected by the user, who did not want libretro.
2. **Our own N64 and PSP engines from scratch.** Full control, years behind existing ones; replaced by 3.
3. **Build on open-source emulators directly.** Picked by the user on 2027-01-01.

## Engines
| System | Base | Files |
|---|---|---|
| NES, SNES, Genesis, N64 | ares v148 (ISC) | .nes .unf / .sfc .smc / .md .gen .smd .bin / .z64 .n64 .v64 |
| PSP | PPSSPP v2.0.2 (GPL 2.0 or later) | .iso .cso .pbp .elf |
| Game Boy, Game Boy Color, GBA | mGBA 0.10.5 (MPL 2.0) | .gb .gbc .gba |
| Nintendo DS | melonDS 1.1 (GPL 3.0 or later) | .nds |
| PlayStation | PCSX-ReARMed (GPL 2.0 or later) | .cue .chd .iso .pbp |
| Saturn | Ymir 0.4.3 (GPL 3.0), with a BIOS of our own (`native/ymir/bios`) | .cue .chd .iso |
| Dreamcast | Flycast 2.7 (GPL 2.0 or later), needs Vulkan | .gdi .cdi .chd .cue |
| GameCube | Dolphin 2612 (GPL 2.0 or later), Vulkan or Direct3D 11 | .iso .gcm .rvz .gcz .ciso |
| Xbox | xemu 0.8.141 (GPL 2.0), needs Vulkan and the console's boot ROM and BIOS | .iso .xiso |
| PS Vita | Vita3K, commit 22790fd (GPL 2.0 or later), needs Vulkan and, for games that were sold, Sony's firmware | .vpk .zip |
| PlayStation 2 | PCSX2 2.8.2 (GPL 3.0 or later), needs the console's BIOS | .iso .chd .cso .cue .elf |
| PlayStation 3 | RPCS3, commit b14e959 (GPL 2.0), needs Vulkan and, for games that were sold, Sony's firmware | .iso, folder, .pkg .elf .self |

The systems from Game Boy on were added after the first version. All engines are pinned git submodules. Each is wrapped in a small native library of ours with the same plain C interface, `richemu_core.h`, so the C# side has one engine host. Changes to upstream code are kept as small patch files in `native/patches`.

N64 uses ares's Vulkan renderer and needs current graphics drivers. ares calls its N64 support experimental in places, so some games will have problems. Only the Xbox, the PS Vita, the PlayStation 2 and the PlayStation 3 need files from their makers: no free replacement for them runs their games. For the others, where the engine has no replacement for it, RichEMU brings one (the Saturn). People can still supply the real one. Engines added later draw without a window of their own and copy each picture to memory, like the first two.

xemu is a whole computer emulator (QEMU) with a program around it. `native/xemu/machine.c` takes the place of that program, so the Xbox runs on threads inside RichEMU's process. It can only be set up once per process, which is enough because every game gets a process of its own. Each game has its own copy of an empty Xbox disk in the engine data folder, where it keeps its saves.

Vita3K's window and settings program are left out, and its picture is read back from Vulkan instead of being shown. The console's clock waits for RichEMU to ask for each frame. Sony's update files are unpacked into the engine data folder the first time and again when they change; each game is installed there once. Vita3K can't save the state of a running game, so RichEMU hides save states for it. The left mouse button and touchscreens act as a finger on the front; holding L2 moves it to the back.

PCSX2's own window, its updater and its network downloads are left out. The console runs on a thread of its own and stops at the start of each vertical blank until RichEMU asks for the next frame. Memory cards are folders that all games share, as on the console, so that a sequel finds the first part's save. Pictures come from Direct3D or Vulkan on Windows and are read back once the graphics card has finished them.

RPCS3 is linked without its Qt program. `native/rpcs3` takes that program's place: one thread starts, pauses and stops the console, the controllers are fed from RichEMU's, and the finished picture is read back from Vulkan. Unlike the other engines it runs by the real clock, so fast-forward doesn't speed it up, and it stops when RichEMU hasn't asked for a frame for a moment, as when the menu is open. Its firmware and `.pkg` games are unpacked into the engine data folder once. RPCS3's save states only work for some games, so RichEMU hides them. RPCS3 allows version 2 of the GPL only and PCSX2 version 3 or later; like xemu and melonDS they never share a process.

Because PPSSPP is GPL, anyone who is given the app must also be able to get its source.

## Library
- The person adds ROM folders. Scanning is read-only and never renames, moves or alters a ROM. Zip files are supported for the cartridge systems.
- Identify by checksum against the No-Intro data in libretro-database (CC BY-SA 4.0, credited in About); PSP by the disc's serial number. Headers and N64 byte order are normalized first. If there is no match, use the cleaned-up file name.
- Metadata: title, region, developer, publisher, genre, release date, players (libretro-database); box art, title screen, screenshot (thumbnails.libretro.com); description (Wikipedia summary, only when its short description contains "video game", with attribution).
- Any match can be corrected by search, and any field and the main picture edited by hand. Hand edits survive a rescan.
- Everything is cached, so the library works offline.

## Playing
- Games run in a separate process (`RichEMU.exe --play <id>`), so a crash cannot take down the library.
- Pause menu: Resume, Save state, Load state (10 slots), Controls, Achievements, Display, Reset, Quit.
- Display: aspect-correct, integer scale or stretch; smooth or sharp.
- TV filter, off at first: scanlines, CRT, or curved CRT. Only for consoles that were played on a television. Built from plain textures and blending instead of shaders, so it works with whatever graphics system SDL picks. The number of lines follows the original console, not the detail it is drawn at.
- Picture settings count for all games or for one. A game's own choices are in `game-settings/<id>.json`; anything not chosen there follows the general settings. New per-game options go in `GameSettings` and `AppSettings.For`.
- Widescreen and 60 fps, off at first. `GamePatches` picks at most one patch of each kind for a game and the engine is told only these names, so no cheat in the same files can run. The PCSX2 patches have no license that lets us pass them on, so each computer downloads them from the project's release (again after two weeks). A patch's own note says how much faster the console's processor has to be.
- HD textures: a pack is copied to the folder where the game's engine looks for it, and is on once it is there.
- With HD textures on (off at first), `TexturePackFinder` searches public GitHub repositories for the game's number, then its title. A result only counts if its files are named the way the engine names textures and not only for other games. Packs are never mirrored: each computer gets them from the author's repository or release. Only pictures and PSP lists are unpacked. GitHub allows ten searches a minute without an account, so a whole library takes a while; a game without a pack is looked up again after two weeks. Flycast and PPSSPP also sharpen textures (xBRZ); the other engines can't.
- Battery saves are written within 5 seconds of a change and on exit, through a temporary file and rename.

## Controller mapping and remapping
Works on plug-in through SDL3; hot-plugging mid-game pauses and resumes. Up to 4 players on N64, 2 on NES, SNES and Genesis, and 1 on PSP. Names below are positions on the 8BitDo (Xbox layout).

| Pad | NES | SNES | Genesis | N64 | PSP |
|---|---|---|---|---|---|
| A (bottom) | A | B | B | A | Cross |
| B (right) | - | A | C | - | Circle |
| X (left) | B | Y | A | B | Square |
| Y (top) | - | X | Y | - | Triangle |
| LB / RB | - | L / R | X / Z | L / R | L / R |
| LT | - | - | - | Z | - |
| D-pad | D-pad | D-pad | D-pad | D-pad | D-pad |
| Left stick | D-pad | D-pad | D-pad | Stick | Nub |
| Right stick | - | - | - | C buttons | - |
| View / Menu | Select / Start | Select / Start | Mode / Start | - / Start | Select / Start |

Pause is **View + Menu pressed together**, or the Guide button where Windows passes it through.

Remapping:
- Choose a control, press the new button. Any button, trigger or stick direction can go to any control; one control can have several bindings.
- If the button is already used, offer Swap, Use for both, or Cancel.
- Three layers, most specific wins: this game, this system, default. Saved per controller model and per player.
- Dead zone and sensitivity per stick, trigger threshold, invert axis, rumble strength, turbo per button.
- Keyboard mapping uses the same screen. Pause hotkey is remappable but can't be left empty. Another combination of buttons must be held for 0.5 s.
- Live test view shows every input as it is pressed. Reset one control, one system, or everything.
- Reachable from the library and from the pause menu; changes apply at once.
- L4/R4 reportedly only copy other buttons inside the controller. If SDL does report them, they become bindable like any other.

## RetroAchievements
- Uses the official rcheevos library with a unique user agent, `RichEMU/<version>`.
- Password goes only to RetroAchievements; only the returned token is kept, encrypted with Windows DPAPI.
- Unlock pop-ups, progress, rich presence, and a trophy list per game with locked and unlocked badges.
- Softcore only. Hardcore stays hidden until RetroAchievements approves the app. Leaderboards come with it, because RetroAchievements turns them off in softcore.
- Offline or failed login never stops a game from starting.

## Playing together nearby
- Asked for on 2027-01-02: co-op over a local network, and over Wi-Fi hardware directly, finding nearby devices by itself. One screen covers both.
- Every device runs the game; the host decides each frame's input and guests follow. Chosen over streaming the host's picture, which would need a video encoder and add delay and blur. The cost is that everyone needs the same game file and the same engine version.
- The host's own input has no added delay. A guest's delay adjusts itself to the connection.
- Devices compare samples of the console's memory twice a second. If they ever differ, the host sends the whole state again.
- Only the host saves, loads, restarts and earns trophies. A guest's own progress is never touched.
- NES, SNES and Genesis: 2 players. N64: 4. PSP games need console-to-console wireless, which is a different feature. To allow another system, add it to `CoopGames` and to the engine test that checks it always behaves the same.
- Wi-Fi Direct connections are only accepted after the host agrees on screen.

## Desktop shortcuts
"Create desktop shortcut" writes `<title>.lnk` with an icon made from the game's art. It opens fullscreen without showing the library; quitting returns to the desktop. If the ROM has moved, it says so and offers to locate it.

## How it is made
C# on .NET 10 (long-term support), Avalonia for the library, SDL3 for the player window, sound and controllers, SkiaSharp for the pause menu, SQLite for the library. Developed and tested on macOS. The Windows x64 build is made by GitHub Actions in the private `richemu` repository, as a self-contained folder, so nothing needs installing.

## What can't be checked from this Mac
The Windows build running, the real 8BitDo, the .lnk files and DPAPI. These go on a short checklist for the user's PC and are reported as unverified until then.

## Look
True black everywhere, for OLED screens. The RichEMU name is set in Delta Corps Priest in neon green (#39FF14), and the same green marks whatever is selected. Game art supplies the rest of the color.

## Left to the builder
Screen layout and styling, and internal file layout.
