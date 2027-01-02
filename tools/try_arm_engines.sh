#!/bin/bash
# Runs the phone's ARM engines on an ARM computer, with Android's own C library from Termux. usage: tools/try_arm_engines.sh <folder with smoke programs> <folder with games>
cat > inside.sh <<'IN'
export LD_LIBRARY_PATH=/check:$PREFIX/lib HOME=/data/data/com.termux/files/home
(apt-get update && apt-get install -y mesa-vulkan-icd-swrast vulkan-loader-generic) 2>&1 | tail -3
failed=0
play() { # <engine> <number of the system> <game>
  echo "== $3"; export RICH_DATA=$HOME/$1; mkdir -p $RICH_DATA
  timeout 90 /check/smoke_$1 $2 /roms/$3 /check/resources 120 > out.txt 2>&1; code=$?; if [ $code = 0 ]; then tail -4 out.txt; else tail -40 out.txt; fi
  [ $code = 0 ] && grep -q "^frame 119: picture [1-9][0-9]" out.txt || { echo "::error::$3 failed on ARM ($code): $(tail -1 out.txt)"; failed=1; }
}
cd $HOME
IN
python3 - >> inside.sh <<'E2'
import re
names=dict(re.findall(r"RICH_(\w+) = (\d+)",re.search(r"enum rich_system \{(.*?)\}",open("native/include/richemu_core.h").read(),re.S)[1]))
find=lambda *w: next(names[x] for x in w if x in names)
for engine,game,*system in [("ares","Nes.nes","NES"),("ares","Snes.sfc","SNES"),("ares","Genesis.md","GENESIS"),("ares","N64.z64","N64"),("mgba","GameBoy.gb","GB","GAME_BOY","GAMEBOY"),("mgba","Gba.gba","GBA"),
    ("melonds","Ds.nds","DS","NDS"),("pcsx","Ps1.bin","PS1","PSX"),("ymir","Saturn.iso","SATURN"),("ppsspp","Psp.elf","PSP"),("flycast","Dreamcast.chd","DREAMCAST"),("dolphin","GameCube.iso","GAMECUBE")]:
    print("play",engine,find(*system),game)
E2
echo 'exit $failed' >> inside.sh
chmod -R a+rwX "$1" "$2"; chmod a+rx "$1"/smoke_* inside.sh
docker run --rm --privileged -v "$(realpath "$1")":/check -v "$(realpath "$2")":/roms:ro -v "$PWD/inside.sh":/inside.sh:ro termux/termux-docker:aarch64 bash /inside.sh
