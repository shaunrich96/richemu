// RichEMU's interface to xemu: finds the console's files, and hands over pictures, sound and controllers.
// The Xbox itself is in machine.c.
#include "richemu_host.hpp"
#include "machine.h"

#include <atomic>
#include <cstring>
#include <fstream>

namespace fs = std::filesystem;

namespace {

bool loaded = false;
std::mutex errorLock, pictureLock, padLock;
std::string problem;
std::vector<uint32_t> fresh; // the newest picture, written by the graphics thread
int freshWidth = 0, freshHeight = 0;
bool isFresh = false;
RichXboxPad padsNow[RICH_MAX_PLAYERS];
std::vector<uint8_t> state; // between asking for its size and copying it

std::string text(const fs::path& path) {
  auto utf8 = path.u8string();
  return {utf8.begin(), utf8.end()};
}

std::string takeProblem(const char* otherwise) {
  std::lock_guard guard(errorLock);
  return problem.empty() ? otherwise : problem;
}

struct Files { std::string boot, bios; };

// The person's copies, whatever they are called: only the size tells what they are. They have a folder of their own,
// because BIOS files of other consoles have the same sizes.
Files findFiles() {
  Files found;
  std::error_code problem;
  std::vector<fs::path> files;
  for(auto& entry : fs::directory_iterator(rich::path(rich::option("system")) / "xbox", problem)) if(entry.is_regular_file(problem)) files.push_back(entry.path());
  std::sort(files.begin(), files.end());
  for(auto& file : files) {
    auto size = fs::file_size(file, problem);
    if(size == 512 && found.boot.empty()) found.boot = text(file);
    if((size == 256 << 10 || size == 512 << 10 || size == 1 << 20) && found.bios.empty()) found.bios = text(file);
  }
  return found;
}

// A game's own copy of the console's disk, which holds its saves. It starts as an empty, formatted one.
bool prepareDisk(const fs::path& disk) {
  std::error_code problem;
  if(fs::exists(disk, problem)) return true;
  fs::create_directories(disk.parent_path(), problem);
  auto part = disk;
  part += ".new";
  return fs::copy_file(rich::path(rich::option("resources")) / "xemu/xbox_hdd.qcow2", part, fs::copy_options::overwrite_existing, problem) && (fs::rename(part, disk, problem), !problem);
}

int16_t axis(int value) { return (int16_t)std::clamp(value, -32768, 32767); }

void readPads() {
  static const std::pair<int, int> buttons[] = {
    {RICH_A, 0}, {RICH_B, 1}, {RICH_X, 2}, {RICH_Y, 3}, {RICH_LEFT, 4}, {RICH_UP, 5}, {RICH_RIGHT, 6}, {RICH_DOWN, 7},
    {RICH_SELECT, 8}, {RICH_START, 9}, {RICH_L2, 10}, {RICH_R2, 11}, {RICH_L3, 12}, {RICH_R3, 13}};
  for(int player = 0; player < RICH_MAX_PLAYERS; player++) {
    auto& from = rich::pads[player];
    RichXboxPad pad = {};
    for(auto [button, bit] : buttons) if(from.buttons[button]) pad.buttons |= 1 << bit;
    pad.axes[0] = axis(from.buttons[RICH_L] ? 32767 : from.axes[RICH_TRIGGER_L]);
    pad.axes[1] = axis(from.buttons[RICH_R] ? 32767 : from.axes[RICH_TRIGGER_R]);
    pad.axes[2] = axis(from.x), pad.axes[3] = axis(-from.y); // up is positive on the Xbox
    pad.axes[4] = axis(from.axes[RICH_RIGHT_X]), pad.axes[5] = axis(-from.axes[RICH_RIGHT_Y]);
    bool used = pad.buttons != 0;
    for(int value : pad.axes) used |= std::abs(value) > 16000;
    // The others plug in when somebody uses them, so that games don't wait for players who aren't there.
    if(used && !(rich_machine_pads() >> player & 1)) rich_machine_plug(player);
    std::lock_guard guard(padLock);
    padsNow[player] = pad;
  }
}

}

extern "C" {

void rich_xbox_pad(int player, RichXboxPad* pad) {
  std::lock_guard guard(padLock);
  *pad = padsNow[player];
}

void rich_xbox_rumble(int player, uint16_t strong, uint16_t weak) { rich::pads[player].strong = strong, rich::pads[player].weak = weak; }

void rich_xbox_sound(const int16_t* stereo, int count) { rich::pushAudio(stereo, count); }

void rich_xbox_picture(const void* pixels, int width, int height, int pitch) {
  std::lock_guard guard(pictureLock);
  fresh.resize((size_t)width * height);
  for(int y = 0; y < height; y++) {
    auto from = (const uint32_t*)((const uint8_t*)pixels + (ptrdiff_t)y * pitch);
    auto to = fresh.data() + (size_t)y * width;
    for(int x = 0; x < width; x++) to[x] = from[x] | 0xFF000000;
  }
  freshWidth = width, freshHeight = height, isFresh = true;
}

void rich_xbox_error(const char* message) {
  fprintf(stderr, "xbox: %s\n", message);
  std::lock_guard guard(errorLock);
  if(problem.empty()) problem = message;
}

int rich_load(int system, const char* rom_path, const uint8_t*, size_t) {
  rich_unload();
  problem.clear();
  if(system != RICH_XBOX) return rich::fail("This engine only runs Xbox games.");
  bool valid = false, opened = false;
  if(std::ifstream disc{rich::path(rom_path), std::ios::binary}) {
    opened = true;
    for(long long start : {0ll, 0x18300000ll}) { // the game part alone, or the whole disc with it
      char mark[20] = {};
      disc.clear();
      valid |= disc.seekg(start + 0x10000) && disc.read(mark, 20) && !std::memcmp(mark, "MICROSOFT*XBOX*MEDIA", 20);
    }
  }
  if(!opened) return rich::fail("The game file could not be opened.");
  if(!valid) return rich::fail("This is not a valid game disc for the Xbox.");
  auto files = findFiles();
  bool needsBoot = rich::option("xbox_boot") != "bios"; // our test program starts without a boot ROM
  if(files.bios.empty() || (needsBoot && files.boot.empty()))
    return rich::fail(std::string("Xbox games need two files from the console: its ") + (files.bios.empty() ? files.boot.empty() ? "boot ROM (512 bytes) and its BIOS (256 KB or 1 MB)" : "BIOS (256 KB or 1 MB)" : "boot ROM (512 bytes)")
      + ". Open the BIOS folder in Settings, put them in a folder called xbox there, and try again.");
  auto folder = rich::path(rich::option("data")) / "xbox";
  auto disk = folder / (rich::option("game", "disk") + ".qcow2");
  if(!prepareDisk(disk)) return rich::fail("The Xbox's disk could not be made in " + text(folder) + ". The drive may be full.");
  // The console's identity, which some games sign their saves with. It belongs to the game's disk, so that the two can move to another computer together.
  auto identity = folder / (rich::option("game", "disk") + ".eeprom.bin");
  std::error_code problem;
  if(!fs::exists(identity, problem) && fs::exists(folder / "eeprom.bin", problem)) {
    auto part = identity;
    part += ".part";
    fs::copy_file(folder / "eeprom.bin", part, fs::copy_options::overwrite_existing, problem);
    if(!problem) fs::rename(part, identity, problem);
    if(problem) return rich::fail("The Xbox's settings could not be copied in " + text(folder) + ". The drive may be full.");
  }
  std::string diskName = text(disk), eeprom = text(identity);
  RichXbox xbox = {needsBoot ? files.boot.c_str() : "", files.bios.c_str(), diskName.c_str(), eeprom.c_str(), rom_path, std::clamp(std::atoi(rich::option("xbox_scale", "2").c_str()), 1, 4)};
  if(!rich_machine_start(&xbox)) return rich::fail(takeProblem("The Xbox could not be started."));
  loaded = true;
  rich::width = 640, rich::height = 480;
  rich::pixels.assign(640 * 480, 0xFF000000);
  return 1;
}

void rich_unload(void) {
  if(loaded) rich_machine_pause();
  loaded = false;
  isFresh = false;
  state.clear();
  rich::clear();
}

void rich_reset(void) { if(loaded) rich_machine_reset(); }

void rich_run_frame(void) {
  if(!loaded) return;
  state.clear();
  readPads();
  rich_machine_frame();
  rich::frames++;
  rich::aspect = rich_machine_wide() ? 16.0 / 9 : 4.0 / 3;
  std::lock_guard guard(pictureLock);
  if(!isFresh) return;
  rich::pixels.swap(fresh);
  rich::width = freshWidth, rich::height = freshHeight, isFresh = false;
}

int rich_status(void) { return !loaded || rich_machine_running() ? 0 : 1; }
double rich_frame_rate(void) { return 60; }

size_t rich_get_state(uint8_t* data, size_t capacity) {
  if(!loaded) return 0;
  if(state.empty()) {
    problem.clear();
    size_t size = 0;
    auto made = (uint8_t*)rich_machine_save(&size);
    if(!made) { rich::error = takeProblem("The game could not be saved."); return 0; }
    state.assign(made, made + size);
    free(made);
  }
  if(data && capacity >= state.size()) std::copy(state.begin(), state.end(), data);
  return state.size();
}

int rich_set_state(const uint8_t* data, size_t size) {
  if(!loaded) return 0;
  problem.clear();
  state.clear();
  if(rich_machine_load(data, size)) return 1;
  rich::error = takeProblem("This save state could not be loaded.");
  return 0;
}

// Games save on the console's disk, which is a file in the data folder.
size_t rich_get_save(uint8_t*, size_t) { return 0; }

uint32_t rich_read_memory(uint32_t address, uint8_t* data, uint32_t size) { return loaded ? rich_machine_read(address, data, size) : 0; }

}
