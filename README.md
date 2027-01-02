# RichEMU
An app for Windows and Android for playing your games from these systems:

| System | Runs on |
|---|---|
| NES, SNES, Genesis, Nintendo 64 | ares |
| Game Boy, Game Boy Color, Game Boy Advance | mGBA |
| Nintendo DS | melonDS |
| GameCube | Dolphin |
| PlayStation | PCSX-ReARMed |
| PSP | PPSSPP |
| Sega Saturn | Ymir |
| Dreamcast | Flycast |
| Xbox | xemu |
| PS Vita | Vita3K |
| PlayStation 2 | PCSX2 |
| PlayStation 3 | RPCS3 |

Xbox, PS Vita, PlayStation 2 and PlayStation 3 games play on Windows only. See [Android](#android).

You supply your own games. Some consoles also need files of their own, which **Settings > Set up BIOS files** takes care of. It shows what is missing, adds files you choose (also from a `.zip`), and searches Downloads, Desktop, Documents and your game folders for them.

- PlayStation 3 and PS Vita: the console's system software, which RichEMU downloads from Sony's own server. Your own `PS3UPDAT.PUP` or `PSVUPDAT.PUP` works too.
- PlayStation 2: a BIOS. RichEMU can download [OpenPS2BIOS](https://github.com/TamaribaEmu/OpenPS2BIOS), a free replacement (MIT license) that runs many games but not all. The BIOS of your own PlayStation 2 is used instead once you add it.
- Xbox: the boot ROM and the BIOS of your own Xbox. Nobody may offer these for download.

No other console needs a BIOS file; a real PlayStation, Saturn or Dreamcast one can be added for games that don't work well without it. RichEMU never downloads a console maker's BIOS from anyone else.

PS Vita games have to be `.vpk` or `.zip` files, and can only be saved inside the game. PlayStation 3 games can be a decrypted `.iso`, an encrypted one with its `.dkey` file next to it, a folder as on the disc, or a `.pkg` with its `.rap` file next to it; they too can only be saved inside the game, and need a fast computer. See `docs/superpowers/specs` for the design.

Games can stay packed in `.zip` or `.7z` files. Cartridge games start straight away. A disc is unpacked the first time it is played, and the copy is
kept in RichEMU's own folder so that the next start is quick; once those copies take more than 30 GB, the ones played longest ago are removed. Files locked with a password, and discs that are a
folder of files rather than an image, can't be played packed.

## The library
**Sort by** orders every shelf by title, when you last played, when a game was added, play time, release date or console. **New collection** makes a shelf of your own;
choose a game and then **Collections** to put it there. Deleting a collection never deletes its games.

## Widescreen, 60 fps and HD textures
Choose a game and then **Settings for this game**. Widescreen and 60 fps come from patches that people made for single games: for the PlayStation 2 RichEMU downloads the
PCSX2 project's list the first time, and for the GameCube it has Dolphin's. Other GameCube and Dreamcast games can show more at the sides instead. Both are off until you turn them on.
Turn on HD textures and RichEMU looks on GitHub for a texture pack made for each PlayStation 2, GameCube, Dreamcast, PSP and PS Vita game, and installs it from its author's page.
You can also add packs yourself (.zip, .7z or a folder). PSP and Dreamcast games without a pack get their textures sharpened. There are no cheats.

## PlayStation games on several discs
When a game asks for another disc, open the pause menu and choose **Change disc**. RichEMU recognizes the discs of a game by their names, such as
`Some Game (Disc 1).cue` and `Some Game (Disc 2).cue`, in one folder or anywhere in the library. A `.pbp` file that holds all discs works too.

The discs share one memory card. Saves that each disc had on a card of its own before are copied to it, and the old cards stay in the
`saves` folder as `battery-before-sharing.sav`. Save states remember which disc was in the console.

## Button response
Modern screens react later than an old TV did. To make up for that, NES, SNES, Genesis, Game Boy, Game Boy Color and Game Boy Advance games show what a button does one
frame (a sixtieth of a second) sooner than the console would. **Settings > Button response**, or **Display and sound** in the pause menu, can make that two frames or turn it off.
The engine runs each frame, looks one or two frames ahead with the buttons as they are, shows that picture, and goes back (`run_ahead` in `native/include/richemu_core.h`).
The game itself and its sound are exactly as without it. It is off while playing together and while the NES light gun is in use, and is lowered for a game that the computer can't run fast enough.

## Playing together
Up to two people (NES, SNES, Genesis) or four (Nintendo 64) can play one game, each on their own device. One person picks a game and chooses
**Play with someone nearby**; the others choose **Join a nearby game**. RichEMU finds devices on the same network, and on Windows also devices within
Wi-Fi range that share no network, using Wi-Fi Direct. Everyone needs their own copy of the game. Progress is saved on the device of whoever offered the game.

Each device runs the whole game, and only button presses are sent (see `src/RichEmu.Coop/CoopSession.cs`).

## Save backup and sync
**Settings > Set up save backup** copies every save and save state to a folder of your choice after each game. Choose a folder that OneDrive, Dropbox or a
similar service keeps the same on all your PCs, and each PC picks up where the last one left off. RichEMU itself sends nothing over the internet.

- If two PCs changed the same save without knowing of each other, neither is replaced. RichEMU asks which one to go on with and keeps the other.
- The last 10 backups of each save stay in the folder (3 of very large ones), and **Bring back an earlier save** returns to any of them.
- A backup is a plain `.zip` whose `files` folder holds the save. Backups are never changed after they are written. See `src/RichEmu.Core/Storage/SaveSync.cs`.

## Recording
On Windows, press F9 during a game, or choose **Record video** in the pause menu, and again to stop. Videos are MP4 files in `Videos\RichEMU` with the game's
picture and sound. Menus, pop-ups and the time spent paused aren't in them. A small red light in the corner of the screen shows that the game is being recorded.
Windows' own encoder makes them, on the graphics card where it can. Settings has a smaller size for slower computers.

## Android
RichEMU runs on phones and tablets with Android 9 or later and a 64-bit ARM processor. It asks for access to all files, because games are often several files in folders of your choosing.

- Buttons appear on the screen during a game, in the layout of its console, and hide while a controller is connected. Touch the picture to use the DS stylus or the NES light gun.
  The pause menu's **Buttons on the screen** makes them fainter or hides them. The phone's Back gesture opens the pause menu.
- Dreamcast, GameCube, PSP and Nintendo 64 games need a graphics chip with Vulkan, and GameCube games a fast phone.
- Playing together works between phones, or between PCs, but not between a phone and a PC, whose engines may calculate slightly differently.
- Recording video, and finding devices that share no network, are only on Windows.

`src/RichEmu.Android` holds what differs from Windows. Each game still runs in a process of its own. `.github/workflows/android.yml` builds the app and plays our test programs on an emulated phone.
For a release it needs the signing key, in the repository's Actions secrets `ANDROID_KEYSTORE` (base64) and `ANDROID_KEYSTORE_PASSWORD`; without them it makes test copies that can't be updated.

## Updates
Every change on `main` that passes its checks is published as a release with a Windows installer and an Android app. Installed copies look
for the newest release on GitHub when the library opens and every six hours after that, download it in the background, and install it the next time the
library opens. Settings can turn this off.
