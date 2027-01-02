# Ymir's own build insists on a shader compiler for its graphics card renderers. Only the software renderer is used here,
# so this compiles its core directly.
cmake_minimum_required(VERSION 3.21)
project(richemu_ymir C CXX)
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)
set(CMAKE_C_VISIBILITY_PRESET hidden)
set(CMAKE_CXX_VISIBILITY_PRESET hidden)
set(CMAKE_VISIBILITY_INLINES_HIDDEN ON)
set(CORE ${RICHEMU_ENGINE_SOURCE}/libs/ymir-core)
set(VENDOR ${RICHEMU_ENGINE_SOURCE}/vendor)
set(CHDR ${VENDOR}/libchdr/libchdr)
set(LZMA ${CHDR}/deps/lzma-26.02)
set(MINIZ ${CHDR}/deps/miniz-3.1.2)
set(ZSTD ${CHDR}/deps/zstd-1.5.7)

file(GLOB_RECURSE core CONFIGURE_DEPENDS ${CORE}/src/ymir/*.cpp)
list(FILTER core EXCLUDE REGEX "d3d12|vulkan|/gpu/|ymir/ymir.cpp|host_cd_(windows|linux|macos)")
file(GLOB chdr ${CHDR}/src/*.c)
add_library(engine STATIC ${core} ${VENDOR}/fmt/src/format.cc ${VENDOR}/fmt/src/os.cc ${VENDOR}/xxHash/xxHash/xxhash.c
  ${VENDOR}/stb/ymir/stb_implementations.cpp ${chdr} ${LZMA}/src/LzmaDec.c ${MINIZ}/miniz.c ${ZSTD}/zstddeclib.c)
target_include_directories(engine PUBLIC ${CORE}/include ${VENDOR}/fmt/include ${VENDOR}/mio/include ${VENDOR}/concurrentqueue/concurrentqueue
  ${VENDOR}/xxHash/xxHash ${VENDOR}/dr_libs/include ${VENDOR}/stb/stb ${VENDOR}/stb/ymir ${CHDR}/include)
target_include_directories(engine PRIVATE ${CORE}/src ${LZMA}/include ${MINIZ} ${ZSTD})
target_compile_definitions(engine PUBLIC Ymir_VERSION="0.4.3" Ymir_VERSION_MAJOR=0 Ymir_VERSION_MINOR=4 Ymir_VERSION_PATCH=3
  Ymir_VERSION_PRERELEASE="" Ymir_VERSION_BUILD="" Ymir_DEV_BUILD=0 Ymir_NIGHTLY_BUILD=0 Ymir_STABLE_BUILD=1 Ymir_LOCAL_BUILD=0
  Ymir_ENABLE_DEVLOG=0 Ymir_DEV_ASSERTIONS=0 Ymir_EXTRA_INLINING=0 YMIR_PLATFORM_HAS_DIRECT3D=0 YMIR_PLATFORM_HAS_VULKAN=0
  YMIR_PLATFORM_HAS_METAL=0 TOML_EXCEPTIONS=0 Ymir_FF_HOST_CD_DRIVES=0 Ymir_core_STATIC_DEFINE STB_VORBIS_HEADER_ONLY)
# Ymir's sources count on its precompiled header.
file(READ ${CORE}/CMakeLists.txt list)
string(REGEX MATCHALL "CXX>:<[a-z_/.]+\\$" headers "${list}")
foreach(header ${headers})
  string(REGEX REPLACE "CXX>:<(.*)\\$" "\\1" header "${header}")
  list(APPEND precompiled "$<$<COMPILE_LANGUAGE:CXX>:<${header}$<ANGLE-R>>")
endforeach()
target_precompile_headers(engine PRIVATE ${precompiled})
if(WIN32)
  target_link_libraries(engine PUBLIC synchronization)
endif()

add_library(richemu_ymir SHARED richemu_ymir.cpp)
target_include_directories(richemu_ymir PRIVATE ../include)
target_link_libraries(richemu_ymir PRIVATE engine)
include(../standalone.cmake)
