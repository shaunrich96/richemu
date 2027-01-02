# Libraries built with GCC on Windows carry its runtime inside, so nothing else has to be shipped.
if(MINGW)
  target_link_options(${PROJECT_NAME} PRIVATE -static -s)
  set_target_properties(${PROJECT_NAME} PROPERTIES PREFIX "")
elseif(UNIX AND NOT APPLE)
  # Keep the engine's own symbols private, so two engines in one process can't mix them up.
  target_link_options(${PROJECT_NAME} PRIVATE -Wl,-Bsymbolic -Wl,--exclude-libs,ALL)
endif()
