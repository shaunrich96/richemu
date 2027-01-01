# RichEMU
A Windows app for playing NES, SNES, N64, Genesis and PSP games, built on ares and PPSSPP.

You supply your own games. See `docs/superpowers/specs` for the design.

## Playing together
Up to two people (NES, SNES, Genesis) or four (Nintendo 64) can play one game, each on their own device. One person picks a game and chooses
**Play with someone nearby**; the others choose **Join a nearby game**. RichEMU finds devices on the same network, and on Windows also devices within
Wi-Fi range that share no network, using Wi-Fi Direct. Everyone needs their own copy of the game. Progress is saved on the device of whoever offered the game.

Each device runs the whole game, and only button presses are sent (see `src/RichEmu.Coop/CoopSession.cs`).

## Updates
Every change on `main` that passes its checks is published as a release with a Windows installer. Installed copies look
for the newest release on GitHub when the library opens and every six hours after that, download it in the background, and install it the next time the
library opens. Settings can turn this off.
