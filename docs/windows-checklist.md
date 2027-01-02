# Checks on a real Windows PC

These need your PC, your controller or your account, so they could not be done while building RichEMU.

1. Run `RichEMU-Setup` and open RichEMU from the Start menu. Windows may warn that the publisher is unknown, because the program isn't signed.
2. Plug in the 8BitDo Ultimate 2C Wired. The library should say it is connected, and the D-pad and A should work.
3. Add your games folder. Names and box art should appear.
4. Play one game for each console. Check picture, sound and speed.
   Xbox: add the boot ROM and BIOS with Settings > Set up BIOS files first.
   PS Vita: with an empty BIOS folder, starting a game offers to download the system software from Sony; choose that and check that the game starts afterwards. The first start of a game takes longer, because both are unpacked.
   PlayStation 2: with an empty BIOS folder, starting a game offers OpenPS2BIOS; choose it and check that the game starts. Then add the BIOS of your PlayStation 2 in Settings > Set up BIOS files and check that the page names it.
   PlayStation 3: as for PS Vita, let RichEMU download the system software from Sony. The first start unpacks it, and the first start of each game can take several minutes while its program is translated; the screen shows how far it is.
5. Press View + Menu together to pause, and again to carry on. Open Controls and remap a button.
6. In Controls, press L4 and R4 and see whether "Pressed now" shows anything new.
7. Unplug the controller during a game. It should pause, then carry on when plugged back in.
8. Play a Nintendo 64 game with rumble.
9. Create a desktop shortcut, close RichEMU and double-click it. The game should open fullscreen, and quitting should return to the desktop.
10. Sign in to RetroAchievements in Settings, restart RichEMU, and check you are still signed in. Earn a trophy.
11. With the Discord app open, start a game. Your Discord profile should show the game's title (not "RichEMU"), its box art, its console and how long you have played, and the game should disappear from it when you quit. Turn it off in Settings and check the next game isn't shown.
12. With RichEMU open on two PCs on the same network, pick a game on one and choose Play with someone nearby. On the other, choose Join a nearby game, join it, then press Start on the first. Both should show the same game, and each controller should move its own player.
13. Repeat with the two PCs on different networks, or on none, but with Wi-Fi turned on and a few metres apart. The game should be listed with "over Wi-Fi", and the first PC should ask before letting the other in.
14. Press F9 during a game, play for a minute and press F9 again. The game should stay as fast as before, and the video in Videos\RichEMU should play with sound that matches the picture. Try an older system and a demanding one, such as PlayStation 2.
15. In an NES, SNES or Genesis game you know well, pause and open Display and sound. Compare Button response set to Same as the console and to Faster: jumps should feel quicker, and nothing should flicker or jump about. Try Fastest as well.
