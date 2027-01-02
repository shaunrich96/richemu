#!/bin/bash
# Plays our test programs on a connected Android emulator, as a person would. usage: tools/try_android.sh <apk> <folder with games>
# Pictures of it go to shots/, and small copies into the log between "picture" lines; tools/log_pictures.py takes them out again.
app=io.github.shaunrich96.richemu files=/data/data/$app/files failed=0
mkdir -p shots
fail() { echo "::error::$1"; failed=1; }
show() { # <name>
  python3 - "$1" <<'PY'
import base64, io, sys
from PIL import Image
try: image = Image.open(f"shots/{sys.argv[1]}.png").convert("RGB")
except Exception as e: sys.exit(f"no picture {sys.argv[1]}: {e}")
image.thumbnail((620, 620)); out = io.BytesIO(); image.save(out, "JPEG", quality=55)
print("picture", sys.argv[1], base64.b64encode(out.getvalue()).decode())
PY
}
screen() { adb exec-out screencap -p > shots/$1.png; show $1; }
# Instructions for the app's own test scripts; see LibraryPanels.cs and TestScript.cs.
prepare() { adb shell am force-stop $app; printf '%s\n' "$@" > checks.env; adb push checks.env $files/checks.env > /dev/null 2>&1; adb shell "chown \$(stat -c %u:%g $files) $files/checks.env; chmod 600 $files/checks.env; restorecon $files/checks.env" > /dev/null 2>&1; }
open() { adb shell am start -W -n $app/.StartActivity "$@" | grep -E "TotalTime|Error"; }
problems() { adb logcat -d -v brief | grep -E "AndroidRuntime|DOTNET|mono-rt|monodroid|F/DEBUG|F/libc|E/RichEMU|F/mono|SDL/|E/SDL" | tail -${1:-60}; adb logcat -c; }

adb root > /dev/null; adb wait-for-device; sleep 2
adb install -g "$1" || exit 1
adb push "$2" /sdcard/Roms > /dev/null
adb shell settings put system accelerometer_rotation 0
# The emulated phone's own pop-ups would cover the app.
adb shell settings put secure immersive_mode_confirmations confirmed; adb shell settings put global hide_error_dialogs 1
adb shell appops set $app MANAGE_EXTERNAL_STORAGE deny

echo "== the first start, without permission to see files"
adb logcat -c; open; sleep 12; screen 01-first
adb shell pidof $app > /dev/null || { fail "the library did not stay open"; problems 150; exit 1; }
problems 15

echo "== adding games"
adb shell appops set $app MANAGE_EXTERNAL_STORAGE allow
prepare "RICHEMU_APP_SCRIPT=3000:folder /sdcard/Roms; 15000:words $files/words.txt"
open; sleep 22; screen 02-library
adb pull $files/words.txt . > /dev/null && grep -q "Gba" words.txt || { fail "the games were not found"; problems 100; }

echo "== playing each console"
# Not N64: the emulated graphics chip lacks what it needs. tools/try_arm_engines.sh has it.
for name in Nes Snes Genesis GameBoy Gba Ds Ps1 Psp Dreamcast GameCube Saturn; do
  adb shell rm -f $files/report.txt $files/shot.png
  prepare "RICHEMU_APP_SCRIPT=2500:play $name" "RICHEMU_TEST_REPORT=$files/report.txt" "RICHEMU_TEST_SCRIPT=5000:expect game; 5200:shot $files/shot.png; 9000:expect game; 9100:quit"
  adb logcat -c; open > /dev/null
  for i in $(seq 40); do sleep 1; adb shell test -s $files/report.txt && break; [ $i = 9 ] && [ $name = Gba ] && screen play-screen; done
  # Where it is stuck, if it is.
  adb shell test -s $files/report.txt || { game=$(adb shell pidof $app:game); [ -n "$game" ] && adb shell debuggerd -b $game | grep -E '^"|librichemu|vulkan' | grep -B1 "#" | cut -c1-200 | head -80; }
  report=$(adb shell cat $files/report.txt 2> /dev/null | tr -d '\r' | tail -1)
  echo "$name: $report"
  case "$report" in *"s played"*) ;; *) fail "$name did not play: $report"; problems 80 ;; esac
  case "$report" in *"Check failed"*) fail "$name: $report" ;; esac
  adb pull $files/shot.png shots/play-$name.png > /dev/null 2>&1 && show play-$name
done

echo "== by hand: buttons on the screen, the menu, turning the phone, leaving and coming back"
adb shell am broadcast -a android.intent.action.CLOSE_SYSTEM_DIALOGS > /dev/null
prepare "RICHEMU_APP_SCRIPT=2500:play Gba"
open > /dev/null; sleep 12; screen hand-1-game
size=$(adb shell wm size | grep -o '[0-9]*x[0-9]*' | tail -1); w=${size%x*} h=${size#*x}
adb shell input swipe $((w * 89 / 100)) $((h * 80 / 100)) $((w * 89 / 100)) $((h * 80 / 100)) 2500 & sleep 1.2; screen hand-2-a; wait
adb shell input keyevent BACK; sleep 2; screen hand-3-menu
adb shell input keyevent BACK; sleep 2
adb shell cmd window user-rotation lock 1; sleep 4; screen hand-4-turned
adb shell am start -a android.settings.SETTINGS > /dev/null
# Android only tells the game once the other app has drawn itself, which takes a while here.
state() { adb shell dumpsys activity activities | grep -A25 "Hist .*GameActivity" | grep -oE "state=[A-Z]+" | head -1; }
for i in $(seq 30); do sleep 1; [ "$(state)" = state=STOPPED ] && break; done; echo "the game's screen after $i s: $(state)"; sleep 2
adb shell dumpsys activity activities | grep topResumedActivity | grep -q $app && fail "the game did not make way for another app"
adb shell pidof $app:game > /dev/null || fail "the game did not survive going to another app"
adb shell am start -n $app/.StartActivity -a android.intent.action.MAIN -c android.intent.category.LAUNCHER > /dev/null; sleep 4; screen hand-5-back
# The green line of the pause menu. Pausing is also what saves everything, as Android may end an app that isn't in front.
python3 -c "from PIL import Image; i = Image.open('shots/hand-5-back.png').convert('RGB').resize((200, 200)); raise SystemExit(sum(g > 200 and r < 100 and b < 80 for r, g, b in i.getdata()) < 200)" || fail "the game was not paused while another app was open"
adb shell dumpsys activity activities | grep -E "topResumedActivity|Hist +#" | tr -s ' ' | cut -c1-140
adb shell dumpsys activity activities | grep topResumedActivity | grep -q GameActivity || fail "coming back did not show the game"
adb shell input keyevent BACK; sleep 2; screen hand-6-resumed
adb shell cmd window user-rotation lock 0; sleep 3
adb shell kill $(adb shell pidof $app:game); sleep 4; screen hand-7-library
adb shell dumpsys activity activities | grep topResumedActivity | grep -q MainActivity || fail "the library did not return after a game"
problems 40
exit $failed
