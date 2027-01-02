#!/bin/bash
# Downloads the sources of one engine, without the parts that RichEMU leaves out. usage: tools/fetch_engine.sh <engine>, as in native/build.py
set -e
cd "$(dirname "$0")/.."
name=$1 folder=$1
case $name in achievements) folder=rcheevos ;; melonds) folder=melonDS ;; pcsx) folder=pcsx_rearmed ;; esac
git submodule update --init --depth 1 third_party/$folder
cd third_party/$folder
parts() { git submodule update --init --depth 1 --jobs 8 "$@"; }
case $name in
  ppsspp)
    parts libretro/libretro-common ext/armips ext/glslang ext/SPIRV-Cross ext/rapidjson ext/miniupnp ext/zstd ext/cpu_features ext/rcheevos ext/libchdr \
      ext/lua ext/freetype ext/nanosvg ext/aemu_postoffice ext/discord-rpc ext/OpenXR-SDK
    git -C ext/armips submodule update --init --recursive --depth 1
    if [ "$RICHEMU_TARGET" = Android ]; then
      parts ext/oboe ext/libadrenotools
      git -C ext/libadrenotools submodule update --init --recursive --depth 1
    fi ;;
  pcsx) parts deps/libchdr deps/lightrec deps/lightning deps/mman ;;
  ymir) parts vendor/mio vendor/concurrentqueue/concurrentqueue vendor/xxHash/xxHash vendor/libchdr/libchdr vendor/fmt vendor/stb/stb ;;
  flycast)
    parts core/deps/libchdr core/deps/Vulkan-Headers core/deps/VulkanMemoryAllocator core/deps/glslang core/deps/xbyak core/deps/asio core/deps/tinygettext core/deps/libjuice
    git -C core/deps/tinygettext submodule update --init --depth 1 external/tinycmmc
    if [ "$RICHEMU_TARGET" = Android ]; then parts $(git config -f .gitmodules --get-regexp '\.path$' | cut -d' ' -f2 | grep -E 'vixl|adrenotools' || true); fi ;;
  dolphin)
    cd Externals
    parts SFML/SFML Vulkan-Headers VulkanMemoryAllocator bzip2/bzip2 cpp-ipc/cpp-ipc cpp-optparse/cpp-optparse curl/curl enet/enet fmt/fmt \
      glslang/glslang imgui/imgui implot/implot libspng/libspng lz4/lz4 minizip-ng/minizip-ng pugixml/pugixml spirv_cross/SPIRV-Cross tinygltf/tinygltf \
      watcher/watcher wil xxhash/xxHash zlib-ng/zlib-ng zstd/zstd libusb/libusb hidapi/hidapi-src
    if [ "$RICHEMU_TARGET" = Android ]; then
      parts libadrenotools
      git -C libadrenotools submodule update --init --recursive --depth 1
    fi ;;
  vita3k) git submodule update --init --recursive --depth 1 --jobs 8 ;;
  # All but LLVM, which build.py fetches ready-made, and parts that RichEMU leaves out.
  rpcs3) parts $(git config -f .gitmodules --get-regexp '\.path$' | cut -d' ' -f2 | grep -vE 'llvm|discord-rpc|feralinteractive') ;;
esac
