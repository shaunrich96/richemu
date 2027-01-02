// What every newer engine library shares: options, pads, the picture and the sound queue, and the exports that only
// touch those. Include it in exactly one source file of a library; the engine defines the other exports.
#pragma once
#include "richemu_core.h"

#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <deque>
#include <filesystem>
#include <map>
#include <mutex>
#include <string>
#include <vector>

namespace rich {

struct Pad {
  bool buttons[RICH_BUTTON_COUNT] = {};
  int x = 0, y = 0, axes[RICH_AXIS_COUNT] = {};
  double pointerX = -1, pointerY = -1;
  bool pointerPressed = false;
  uint16_t strong = 0, weak = 0;
};

inline std::map<std::string, std::string> options;
inline std::string error;
inline Pad pads[RICH_MAX_PLAYERS];
inline std::vector<uint32_t> pixels;
inline uint32_t width = 0, height = 0;
inline uint64_t frames = 0;
inline double aspect = 4.0 / 3.0;
inline int sampleRate = 48000;
inline std::mutex audioLock;
inline std::deque<int16_t> audio;

inline std::string option(const char* name, const char* fallback = "") {
  auto found = options.find(name);
  return found == options.end() || found->second.empty() ? fallback : found->second;
}

inline int fail(const std::string& message) {
  rich_unload();
  error = message;
  return 0;
}

inline std::filesystem::path path(const std::string& utf8) {
  return std::filesystem::path(reinterpret_cast<const char8_t*>(utf8.c_str()));
}

inline FILE* open(const std::filesystem::path& file) {
#if defined(_WIN32)
  return _wfopen(file.c_str(), L"rb");
#else
  return fopen(file.c_str(), "rb");
#endif
}

inline bool read(const std::filesystem::path& file, std::vector<uint8_t>& data) {
  std::error_code problem;
  auto size = std::filesystem::file_size(file, problem);
  if(problem) return false;
  FILE* stream = open(file);
  if(!stream) return false;
  data.resize((size_t)size);
  bool complete = fread(data.data(), 1, data.size(), stream) == data.size();
  fclose(stream);
  return complete;
}

inline void pushAudio(const int16_t* stereo, size_t count) {
  std::lock_guard guard(audioLock);
  // Never hold more than half a second if nobody is listening.
  if(audio.size() > (size_t)sampleRate) audio.clear();
  audio.insert(audio.end(), stereo, stereo + count * 2);
}

// Call from rich_unload.
inline void clear() {
  for(auto& pad : pads) pad = {};
  pixels.clear();
  width = height = 0;
  frames = 0;
  std::lock_guard guard(audioLock);
  audio.clear();
}

}

extern "C" {

int rich_api_version(void) { return RICH_API_VERSION; }
const char* rich_last_error(void) { return rich::error.c_str(); }
void rich_set_option(const char* name, const char* value) { rich::options[name] = value; }
int rich_sample_rate(void) { return rich::sampleRate; }

void rich_get_video(rich_video* out) {
  *out = {rich::pixels.data(), rich::width, rich::height, rich::width * 4, rich::aspect, rich::frames};
}

int rich_read_audio(int16_t* samples, int max_frames) {
  std::lock_guard guard(rich::audioLock);
  int count = std::min<int>(max_frames, (int)(rich::audio.size() / 2));
  std::copy_n(rich::audio.begin(), count * 2, samples);
  rich::audio.erase(rich::audio.begin(), rich::audio.begin() + count * 2);
  return count;
}

void rich_set_button(int player, int button, int pressed) {
  if(player >= 0 && player < RICH_MAX_PLAYERS && button >= 0 && button < RICH_BUTTON_COUNT) rich::pads[player].buttons[button] = pressed != 0;
}

void rich_set_stick(int player, int x, int y) {
  if(player >= 0 && player < RICH_MAX_PLAYERS) rich::pads[player].x = x, rich::pads[player].y = y;
}

void rich_set_axis(int player, int axis, int value) {
  if(player >= 0 && player < RICH_MAX_PLAYERS && axis >= 0 && axis < RICH_AXIS_COUNT) rich::pads[player].axes[axis] = value;
}

void rich_set_pointer(int player, double x, double y, int pressed) {
  if(player < 0 || player >= RICH_MAX_PLAYERS) return;
  rich::pads[player].pointerX = x, rich::pads[player].pointerY = y, rich::pads[player].pointerPressed = pressed != 0;
}

void rich_get_rumble(int player, uint16_t* strong, uint16_t* weak) {
  *strong = *weak = 0;
  if(player >= 0 && player < RICH_MAX_PLAYERS) *strong = rich::pads[player].strong, *weak = rich::pads[player].weak;
}

}
