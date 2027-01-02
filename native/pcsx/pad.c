// The engine's controller code, plus a way to ask whether a game switched a DualShock to its sticks.
#include "../../third_party/pcsx_rearmed/libpcsxcore/pad.c"

int richemu_pad_uses_sticks(int pad) { return g.pads[pad].ds.padMode; }
