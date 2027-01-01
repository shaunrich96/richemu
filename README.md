# RichEMU
A Windows app for playing NES, SNES, N64, Genesis and PSP games, built on ares and PPSSPP.

You supply your own games. See `docs/superpowers/specs` for the design.

## Updates
Every change on `main` that passes its checks is published as a release with a Windows installer. Installed copies look
for the newest release on GitHub when the library opens and every six hours after that, download it in the background, and install it the next time the
library opens. Settings can turn this off.
