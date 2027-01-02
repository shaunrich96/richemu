# Included at the end of PCSX2's own build, in place of its window, its updater and its tests.
add_library(richemu_pcsx2 SHARED ${RICHEMU_NATIVE_DIR}/pcsx2/richemu_pcsx2.cpp ${RICHEMU_NATIVE_DIR}/pcsx2/host.cpp)
target_include_directories(richemu_pcsx2 PRIVATE ${CMAKE_BINARY_DIR}/common/include ${CMAKE_SOURCE_DIR}/pcsx2 ${RICHEMU_NATIVE_DIR}/include)
target_link_libraries(richemu_pcsx2 PRIVATE PCSX2_FLAGS PCSX2 Shaderc::shaderc_shared)
set_target_properties(richemu_pcsx2 PROPERTIES CXX_VISIBILITY_PRESET hidden C_VISIBILITY_PRESET hidden)
if(NOT WIN32)
	target_link_options(richemu_pcsx2 PRIVATE -Wl,-Bsymbolic -Wl,--exclude-libs,ALL -Wl,--no-undefined -Wl,--version-script=${RICHEMU_NATIVE_DIR}/pcsx2/exports.map)
endif()
if(WIN32) # vcpkg's WebP is a static library, which needs this one too
	find_library(SHARPYUV_LIBRARY NAMES libsharpyuv sharpyuv REQUIRED)
	target_link_libraries(richemu_pcsx2 PRIVATE ${SHARPYUV_LIBRARY})
endif()
