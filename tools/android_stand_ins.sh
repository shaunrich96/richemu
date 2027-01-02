#!/bin/bash
# Makes stand-ins for the parts of Android that Termux doesn't have, next to the engines that tools/try_arm_engines.sh runs. Nothing of this is in the app.
# They do nothing, except for shared memory. usage: tools/android_stand_ins.sh <folder with engines>
set -e
tools=$ANDROID_NDK_LATEST_HOME/toolchains/llvm/prebuilt/linux-x86_64
$tools/bin/llvm-nm -D --undefined-only "$1"/*.so | awk '$1 == "U" || $1 == "w" { sub(/@.*/, "", $2); print $2 }' | sort -u > needed.txt
for name in android EGL GLESv2 GLESv3 OpenSLES; do
  $tools/bin/llvm-nm -D --defined-only $tools/sysroot/usr/lib/aarch64-linux-android/28/lib$name.so | awk '{ sub(/@.*/, "", $3); print $3, $2 }' | sort -u > has.txt
  {
    [ $name = android ] && cat <<'C'
#define _GNU_SOURCE
#include <sys/syscall.h>
#include <unistd.h>
int ASharedMemory_create(const char* name, unsigned long size) { int file = syscall(SYS_memfd_create, name, 0); if(file >= 0) ftruncate(file, size); return file; }
C
    join needed.txt has.txt | while read symbol kind; do [ $symbol = ASharedMemory_create ] && continue
      case $kind in T|t|W) echo "long $symbol(void) { return 0; }" ;; *) echo "void* $symbol[4];" ;; esac; done
  } > stand_in.c
  $tools/bin/aarch64-linux-android28-clang -w -shared -fPIC -Wl,-soname,lib$name.so stand_in.c -o "$1/lib$name.so"
done
