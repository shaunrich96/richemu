// What richemu_xemu.cpp (the rich_* functions) and machine.c (the Xbox that QEMU emulates) ask of each other.
#pragma once
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef struct RichXbox {
  const char *boot; // the 512 byte boot ROM, or "" when the BIOS starts by itself
  const char *bios, *disk, *eeprom, *disc;
  int scale;
} RichXbox;

// The machine is made once per process. Later games change the disc and the disk, and start it again.
bool rich_machine_start(const RichXbox *xbox);
bool rich_machine_running(void); // false once the machine has ended by itself
void rich_machine_frame(void);   // one 60th of a second
void rich_machine_pause(void);
void rich_machine_reset(void);
bool rich_machine_wide(void);
void *rich_machine_save(size_t *size); // free() it
bool rich_machine_load(const void *data, size_t size);
uint32_t rich_machine_read(uint32_t address, uint8_t *data, uint32_t size);
unsigned rich_machine_pads(void); // which players have a controller plugged in, one bit each
void rich_machine_plug(int player);

// Answered by richemu_xemu.cpp, from any thread.
typedef struct RichXboxPad {
  uint16_t buttons; // enum controller_state_buttons_mask
  int16_t axes[6];  // enum controller_state_axis_index
} RichXboxPad;
void rich_xbox_pad(int player, RichXboxPad *pad);
void rich_xbox_rumble(int player, uint16_t strong, uint16_t weak);
void rich_xbox_sound(const int16_t *stereo, int count);
void rich_xbox_picture(const void *pixels, int width, int height, int pitch);
void rich_xbox_error(const char *message);

#ifdef __cplusplus
}
#endif
