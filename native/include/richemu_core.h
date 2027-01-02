/* The one C interface every RichEMU engine library exports.
   One game per process at a time. Call everything from one thread.
   Functions returning int give 1 for success and 0 for failure; rich_last_error explains failures. */
#pragma once
#include <stddef.h>
#include <stdint.h>

#if defined(_WIN32)
  #define RICH_API __declspec(dllexport)
#else
  #define RICH_API __attribute__((visibility("default")))
#endif

#ifdef __cplusplus
extern "C" {
#endif

#define RICH_API_VERSION 2
#define RICH_MAX_PLAYERS 4
#define RICH_MAX_RUN_AHEAD 2

enum rich_system { RICH_NES = 0, RICH_SNES = 1, RICH_GENESIS = 2, RICH_N64 = 3, RICH_PSP = 4,
  RICH_GB = 5, RICH_GBC = 6, RICH_GBA = 7, RICH_DS = 8, RICH_PS1 = 9, RICH_SATURN = 10, RICH_DREAMCAST = 11, RICH_GAMECUBE = 12, RICH_XBOX = 13, RICH_VITA = 14, RICH_PS2 = 15, RICH_PS3 = 16 };

enum rich_button {
  RICH_UP, RICH_DOWN, RICH_LEFT, RICH_RIGHT,
  RICH_A, RICH_B, RICH_C, RICH_X, RICH_Y, RICH_Z, RICH_L, RICH_R,
  RICH_SELECT, RICH_START, RICH_MODE,
  RICH_C_UP, RICH_C_DOWN, RICH_C_LEFT, RICH_C_RIGHT,
  RICH_CROSS, RICH_CIRCLE, RICH_SQUARE, RICH_TRIANGLE,
  RICH_L2, RICH_R2, RICH_L3, RICH_R3,
  RICH_BUTTON_COUNT
};

/* Sticks are -32768..32767 with right and down positive; triggers are 0..32767. */
enum rich_axis { RICH_RIGHT_X, RICH_RIGHT_Y, RICH_TRIGGER_L, RICH_TRIGGER_R, RICH_AXIS_COUNT };

typedef struct rich_video {
  const uint32_t* pixels; /* 0xAARRGGBB, valid until the next call */
  uint32_t width, height;
  uint32_t pitch;         /* bytes */
  double aspect;          /* display width / height */
  uint64_t frame;         /* goes up when a new picture arrives */
} rich_video;

RICH_API int rich_api_version(void);
RICH_API const char* rich_last_error(void);

/* Options are set before rich_load. Paths are UTF-8.
   "resources": folder with engine data files. "data": writable folder (PSP memory stick, and other files an engine keeps itself).
   "system": folder where the person puts console BIOS files.
   "run_ahead" can be changed at any time: 0 to RICH_MAX_RUN_AHEAD, how many frames early rich_get_video shows what the
   game will draw if the buttons stay as they are. The game, its memory and its sound are not affected. Engines that can't do it ignore it. */
RICH_API void rich_set_option(const char* name, const char* value);

/* save: bytes earlier returned by rich_get_save, or NULL. */
RICH_API int rich_load(int system, const char* rom_path, const uint8_t* save, size_t save_size);
RICH_API void rich_unload(void);
RICH_API void rich_reset(void);
RICH_API void rich_run_frame(void);
/* 0 running, 1 the game closed itself, 2 it crashed. */
RICH_API int rich_status(void);

RICH_API double rich_frame_rate(void);
RICH_API int rich_sample_rate(void);
RICH_API void rich_get_video(rich_video* out);
/* Stereo frames copied into samples (2 * max_frames values). */
RICH_API int rich_read_audio(int16_t* samples, int max_frames);

RICH_API void rich_set_button(int player, int button, int pressed);
/* -32768..32767; right and down are positive. */
RICH_API void rich_set_stick(int player, int x, int y);
/* Everything analog apart from the main stick. Engines ignore what their console lacks. */
RICH_API void rich_set_axis(int player, int axis, int value);
/* A finger, stylus, mouse or light gun. x and y run from 0 to 1 across the whole picture that rich_get_video
   returns, from its top left; anything outside 0..1 is off the screen. pressed is the stylus touching or the trigger.
   Nintendo DS: the picture is both screens, one above the other, and the engine only reacts to the lower half. */
RICH_API void rich_set_pointer(int player, double x, double y, int pressed);
RICH_API void rich_get_rumble(int player, uint16_t* strong, uint16_t* weak);

/* Both return the full size needed; they copy only if capacity is large enough. */
RICH_API size_t rich_get_state(uint8_t* data, size_t capacity);
RICH_API size_t rich_get_save(uint8_t* data, size_t capacity);
RICH_API int rich_set_state(const uint8_t* data, size_t size);

/* Only in engines that can change discs while a game runs (PlayStation).
   rich_disc_count: how many discs the file that is in the console holds.
   rich_insert_disc: inside says which of them, from 0; lid lets the game see the lid open for a moment. On failure the old disc stays. */
RICH_API int rich_disc_count(void);
RICH_API int rich_insert_disc(const char* path, int inside, int lid);

/* RetroAchievements addressing. Returns bytes read. */
RICH_API uint32_t rich_read_memory(uint32_t address, uint8_t* data, uint32_t size);

#ifdef __cplusplus
}
#endif
