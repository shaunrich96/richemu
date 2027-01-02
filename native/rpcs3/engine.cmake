# Included at the end of RPCS3's own build, in place of its windows (and so without Qt), its updater and its tests.
add_library(richemu_rpcs3 SHARED ${RICHEMU_NATIVE_DIR}/rpcs3/richemu_rpcs3.cpp ${RICHEMU_NATIVE_DIR}/rpcs3/pad.cpp ${RICHEMU_NATIVE_DIR}/rpcs3/texts.cpp
	Input/product_info.cpp Input/ps_move_calibration.cpp Input/ps_move_config.cpp Input/ps_move_tracker.cpp Input/raw_mouse_config.cpp rpcs3_version.cpp Input/blob_detector.cpp)
target_include_directories(richemu_rpcs3 PRIVATE ${CMAKE_CURRENT_SOURCE_DIR} ${CMAKE_SOURCE_DIR} ${RICHEMU_NATIVE_DIR}/include ${RICHEMU_NATIVE_DIR}/rpcs3 ${RICHEMU_NATIVE_DIR}/rpcs3/qt)
# The emulator keeps the last six to itself, but its headers need them.
target_link_libraries(richemu_rpcs3 PRIVATE rpcs3_emu 3rdparty::fusion 3rdparty::zlib 3rdparty::zstd 3rdparty::libpng 3rdparty::yaml-cpp 3rdparty::glslang 3rdparty::libcurl)
set_target_properties(richemu_rpcs3 PROPERTIES CXX_SCAN_FOR_MODULES OFF CXX_VISIBILITY_PRESET hidden C_VISIBILITY_PRESET hidden)
if(WIN32)
	target_compile_definitions(richemu_rpcs3 PRIVATE UNICODE _UNICODE)
	target_link_libraries(richemu_rpcs3 PRIVATE ws2_32 Iphlpapi Winmm Psapi gdi32 setupapi)
else()
	if(X11_FOUND)
		target_link_libraries(richemu_rpcs3 PRIVATE X11::X11)
	endif()
	target_link_libraries(richemu_rpcs3 PRIVATE ${CMAKE_DL_LIBS} rt)
	target_link_options(richemu_rpcs3 PRIVATE -Wl,-Bsymbolic -Wl,--no-undefined -Wl,--version-script=${RICHEMU_NATIVE_DIR}/rpcs3/exports.map)
endif()
if(NOT MSVC)
	# RPCS3's own rules for style, which RichEMU's files don't follow.
	target_compile_options(richemu_rpcs3 PRIVATE -Wno-old-style-cast -Wno-sign-compare)
endif()
