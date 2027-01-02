# PCSX-ReARMed's own build files only know its programs, so the list of sources follows its Makefile.
cmake_minimum_required(VERSION 3.21)
project(richemu_pcsx C CXX)
string(TOLOWER "${CMAKE_SYSTEM_PROCESSOR}" processor)
if(processor MATCHES "aarch64|arm64")
  # The engine's own recompiler and graphics code for ARM, both much faster there than what it uses elsewhere.
  set(ARM ON)
  enable_language(ASM)
endif()
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)
set(CMAKE_C_VISIBILITY_PRESET hidden)
set(CMAKE_CXX_VISIBILITY_PRESET hidden)
set(S ${RICHEMU_ENGINE_SOURCE})
set(CHDR ${S}/deps/libchdr)
set(LZMA ${CHDR}/deps/lzma-26.02)
set(MINIZ ${CHDR}/deps/miniz-3.1.2)

file(GLOB chdr ${CHDR}/src/*.c)
add_library(engine STATIC
  ${chdr} ${LZMA}/src/LzmaDec.c ${CHDR}/deps/zstd-1.5.7/zstddeclib.c ${MINIZ}/miniz.c
  ${S}/frontend/main.c ${S}/frontend/plugin.c ${S}/frontend/cspace.c
  ${S}/libpcsxcore/cdriso.c ${S}/libpcsxcore/cdrom.c ${S}/libpcsxcore/cdrom-async.c ${S}/libpcsxcore/cheat.c
  ${S}/libpcsxcore/database.c ${S}/libpcsxcore/decode_xa.c ${S}/libpcsxcore/mdec.c ${S}/libpcsxcore/misc.c
  ${S}/libpcsxcore/plugins.c ${S}/libpcsxcore/ppf.c ${S}/libpcsxcore/psxbios.c ${S}/libpcsxcore/psxcommon.c
  ${S}/libpcsxcore/psxcounters.c ${S}/libpcsxcore/psxdma.c ${S}/libpcsxcore/psxhw.c ${S}/libpcsxcore/psxinterpreter.c
  ${S}/libpcsxcore/psxmem.c ${S}/libpcsxcore/psxevents.c ${S}/libpcsxcore/r3000a.c ${S}/libpcsxcore/sio.c
  ${S}/libpcsxcore/spu.c ${S}/libpcsxcore/gpu.c ${S}/libpcsxcore/gte.c ${S}/libpcsxcore/gte_nf.c ${S}/libpcsxcore/gte_divider.c
  ${S}/libpcsxcore/new_dynarec/emu_if.c pad.c
  ${S}/plugins/dfsound/dma.c ${S}/plugins/dfsound/freeze.c ${S}/plugins/dfsound/registers.c ${S}/plugins/dfsound/spu.c ${S}/plugins/dfsound/out.c
  ${S}/plugins/gpulib/gpu.c ${S}/plugins/gpulib/vout_pl.c ${S}/plugins/gpulib/prim.c
  ${S}/plugins/gpu_neon/psx_gpu_if.c)
set(gpu NEON_BUILD TEXTURE_CACHE_4BPP TEXTURE_CACHE_8BPP)
if(ARM)
  target_sources(engine PRIVATE ${S}/libpcsxcore/new_dynarec/new_dynarec.c ${S}/libpcsxcore/new_dynarec/pcsxmem.c ${S}/libpcsxcore/new_dynarec/linkage_arm64.S
    ${S}/libpcsxcore/gte_arm64.S ${S}/libpcsxcore/gte_nf_arm64.S ${S}/plugins/gpu_neon/psx_gpu/psx_gpu_arm64_neon.S)
  set_source_files_properties(${S}/libpcsxcore/new_dynarec/new_dynarec.c PROPERTIES COMPILE_OPTIONS -O2)
else()
  target_sources(engine PRIVATE ${S}/libpcsxcore/lightrec/plugin.c ${S}/plugins/gpu_neon/psx_gpu/psx_gpu_simd.c
    ${S}/deps/lightrec/tlsf/tlsf.c ${S}/deps/lightrec/blockcache.c ${S}/deps/lightrec/constprop.c ${S}/deps/lightrec/disassembler.c
    ${S}/deps/lightrec/emitter.c ${S}/deps/lightrec/interpreter.c ${S}/deps/lightrec/lightrec.c ${S}/deps/lightrec/memmanager.c
    ${S}/deps/lightrec/optimizer.c ${S}/deps/lightrec/regcache.c
    ${S}/deps/lightning/lib/jit_disasm.c ${S}/deps/lightning/lib/jit_memory.c ${S}/deps/lightning/lib/jit_names.c
    ${S}/deps/lightning/lib/jit_note.c ${S}/deps/lightning/lib/jit_print.c ${S}/deps/lightning/lib/jit_size.c ${S}/deps/lightning/lib/lightning.c)
  target_compile_definitions(engine PUBLIC LIGHTREC LIGHTREC_STATIC LIGHTREC_CUSTOM_MAP=0 LIGHTREC_CODE_INV=0 LIGHTREC_ENABLE_THREADED_COMPILER=0
    LIGHTREC_ENABLE_DISASSEMBLER=0 LIGHTREC_NO_DEBUG=1)
  target_compile_options(engine PRIVATE -mssse3)
  list(APPEND gpu SIMD_BUILD)
endif()

file(WRITE ${CMAKE_BINARY_DIR}/generated/revision.h "#define REV \"RichEMU\"\n")
target_include_directories(engine PUBLIC ${S}/include ${S}/deps/lightning/include ${S}/deps/lightrec ${S}/include/lightning ${S}/include/lightrec
  ${CHDR}/include ${MINIZ} ${CMAKE_BINARY_DIR}/generated)
target_include_directories(engine PRIVATE ${S} ${LZMA}/include)
target_compile_definitions(engine PUBLIC GPU_NEON HAVE_CHD USE_MINIZ NO_FRONTEND NO_DYLIB P_HAVE_MMAP=1 P_HAVE_POSIX_MEMALIGN=$<NOT:$<BOOL:${WIN32}>>
  DISABLE_MEM_LUTS=0 _FILE_OFFSET_BITS=64)
target_compile_definitions(engine PRIVATE MINIZ_NO_STDIO MINIZ_NO_DEFLATE_APIS MINIZ_NO_ARCHIVE_APIS HAVE_MMAP=P_HAVE_MMAP
  WANT_SUBCODE=1 WANT_RAW_DATA_SECTOR=1 VERIFY_BLOCK_CRC=1)
target_compile_options(engine PRIVATE -ffast-math -O3 -fno-strict-aliasing -w)
set_source_files_properties(${S}/plugins/gpu_neon/psx_gpu_if.c ${S}/plugins/gpu_neon/psx_gpu/psx_gpu_simd.c PROPERTIES
  COMPILE_DEFINITIONS "${gpu}")
# Without this the engine prints to the terminal; richemu_pcsx.cpp has its own SysPrintf.
set_source_files_properties(${S}/frontend/main.c PROPERTIES COMPILE_DEFINITIONS HAVE_LIBRETRO)
if(WIN32)
  target_sources(engine PRIVATE ${S}/deps/mman/mman.c)
  target_include_directories(engine PRIVATE ${S}/include/mman ${S}/deps/mman)
  target_compile_definitions(engine PRIVATE __WIN32__)
  set_source_files_properties(${S}/deps/lightning/lib/lightning.c PROPERTIES COMPILE_DEFINITIONS mprotect=_mprotect)
  # File names arrive as UTF-8, which fopen does not understand on Windows.
  target_compile_options(engine PRIVATE -include ${CMAKE_CURRENT_SOURCE_DIR}/utf8_files.h)
endif()

add_library(richemu_pcsx SHARED richemu_pcsx.cpp chd.cpp)
target_include_directories(richemu_pcsx PRIVATE ../include ${S})
target_link_libraries(richemu_pcsx PRIVATE engine)
if(UNIX)
  target_link_libraries(richemu_pcsx PRIVATE m)
endif()
include(../standalone.cmake)
