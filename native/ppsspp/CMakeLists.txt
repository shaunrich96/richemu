add_library(richemu_ppsspp SHARED richemu_ppsspp.cpp)
target_include_directories(richemu_ppsspp PRIVATE ../include ${CMAKE_SOURCE_DIR})
target_link_libraries(richemu_ppsspp PRIVATE Core)
set_target_properties(richemu_ppsspp PROPERTIES CXX_VISIBILITY_PRESET hidden)
if(APPLE)
  target_sources(richemu_ppsspp PRIVATE ${CMAKE_SOURCE_DIR}/Common/Render/Text/draw_text_cocoa.mm)
  set_source_files_properties(${CMAKE_SOURCE_DIR}/Common/Render/Text/draw_text_cocoa.mm PROPERTIES COMPILE_FLAGS -fobjc-arc)
  target_link_libraries(richemu_ppsspp PRIVATE "-framework Cocoa" "-framework QuartzCore" "-framework IOKit")
elseif(WIN32)
  target_sources(richemu_ppsspp PRIVATE
    ${CMAKE_SOURCE_DIR}/Windows/CaptureDevice.cpp
    ${CMAKE_SOURCE_DIR}/Windows/W32Util/Misc.cpp
    ${CMAKE_SOURCE_DIR}/Windows/W32Util/ShellUtil.cpp)
  target_link_libraries(richemu_ppsspp PRIVATE d2d1 dwrite d3d11 mfuuid comctl32)
endif()
