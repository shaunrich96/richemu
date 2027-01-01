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

You supply your own games. Saturn games also need the console's BIOS, in the BIOS folder that Settings opens. See `docs/superpowers/specs` for the design.

## Updates
Every change on `main` that passes its checks is published as a release with a Windows installer. Installed copies look
for the newest release on GitHub when the library opens and every six hours after that, download it in the background, and install it the next time the
library opens. Settings can turn this off.
