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

You supply your own games. The Xbox also needs two files from the console itself, its boot ROM and its BIOS, in a folder named `xbox` inside the BIOS folder that Settings opens. PS Vita games need Sony's update files, `PSVUPDAT.PUP` and the font package `PSP2UPDAT.PUP`, which the button **Add PS Vita update files** in Settings takes. No other console needs a BIOS file; a real one can be put in the BIOS folder for games that don't work well without it. PS Vita games have to be `.vpk` or `.zip` files, and can only be saved inside the game. See `docs/superpowers/specs` for the design.

## Playing together
Up to two people (NES, SNES, Genesis) or four (Nintendo 64) can play one game, each on their own device. One person picks a game and chooses
**Play with someone nearby**; the others choose **Join a nearby game**. RichEMU finds devices on the same network, and on Windows also devices within
Wi-Fi range that share no network, using Wi-Fi Direct. Everyone needs their own copy of the game. Progress is saved on the device of whoever offered the game.

Each device runs the whole game, and only button presses are sent (see `src/RichEmu.Coop/CoopSession.cs`).

## Updates
Every change on `main` that passes its checks is published as a release with a Windows installer. Installed copies look
for the newest release on GitHub when the library opens and every six hours after that, download it in the background, and install it the next time the
library opens. Settings can turn this off.
