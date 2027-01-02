#!/bin/bash
# Puts the engines' data and the licenses in one file for the Android app. usage: tools/pack_android.sh <android-arm64 or android-x64>
set -e
cd "$(dirname "$0")/.."
rm -rf build/android; mkdir -p build/android/all
cp -r "build/native/$1/resources" licenses build/android/all/
(cd build/android/all && zip -qr9 ../resources.zip .)
rm -r build/android/all
ls -l build/android/resources.zip
