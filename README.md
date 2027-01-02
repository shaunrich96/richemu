# RichEMU
A Windows app for playing your games from these systems:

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

You supply your own games. The Xbox also needs two files from the console itself, its boot ROM and its BIOS, in a folder named `xbox` inside the BIOS folder that Settings opens. PS Vita and PlayStation 3 games need the console's system software, which RichEMU downloads from Sony's own server when you first start such a game; your own `PSVUPDAT.PUP` or `PS3UPDAT.PUP` can also be added in Settings. PlayStation 2 games need the BIOS of a real PlayStation 2 in that folder. No other console needs a BIOS file; a real one can be put in the BIOS folder for games that don't work well without it. PS Vita games have to be `.vpk` or `.zip` files, and can only be saved inside the game. PlayStation 3 games can be a decrypted `.iso`, an encrypted one with its `.dkey` file next to it, a folder as on the disc, or a `.pkg` with its `.rap` file next to it; they too can only be saved inside the game, and need a fast computer. See `docs/superpowers/specs` for the design.

## Playing together
Up to two people (NES, SNES, Genesis) or four (Nintendo 64) can play one game, each on their own device. One person picks a game and chooses
**Play with someone nearby**; the others choose **Join a nearby game**. RichEMU finds devices on the same network, and on Windows also devices within
Wi-Fi range that share no network, using Wi-Fi Direct. Everyone needs their own copy of the game. Progress is saved on the device of whoever offered the game.

Each device runs the whole game, and only button presses are sent (see `src/RichEmu.Coop/CoopSession.cs`).

## Updates
Every change on `main` that passes its checks is published as a release with a Windows installer. Installed copies look
for the newest release on GitHub when the library opens and every six hours after that, download it in the background, and install it the next time the
library opens. Settings can turn this off.
