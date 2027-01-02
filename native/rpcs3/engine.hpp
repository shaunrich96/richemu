// What the parts of RichEMU's interface to RPCS3 share.
#pragma once
#include "Emu/localized_string_id.h"

#include <cstdint>
#include <string>

namespace richemu {

// One player's controller, as it was when RichEMU last asked for a frame. Sticks are 0..255 with 128 in the middle.
struct Controller {
  bool connected = false;
  bool pressed[14] = {}; // in the order of `buttons` in pad.cpp
  uint8_t left = 0, right = 0; // the triggers, L2 and R2
  uint8_t sticks[4] = {128, 128, 128, 128};
};

Controller controller(int player);
void setRumble(int player, uint8_t strong, uint8_t weak);

std::string text(localized_string_id id, const char* argument);
std::u32string text32(localized_string_id id, const char* argument);

}
