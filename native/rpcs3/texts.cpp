// RPCS3's own messages, in English. They are written for Qt, so this has just enough of Qt's strings to read them.
#include "stdafx.h"
#include "engine.hpp"

#include <QObject>

#include "rpcs3qt/localized_emu.h"

// Only reached by lists of settings that RichEMU doesn't show.
QString localized_emu::translated_pad_button(pad_button) { return ""; }
QString localized_emu::translated_mouse_button(int) { return ""; }

std::string richemu::text(localized_string_id id, const char* argument) { return localized_emu::get_string(id, argument); }
std::u32string richemu::text32(localized_string_id id, const char* argument) { return localized_emu::get_u32string(id, argument); }
