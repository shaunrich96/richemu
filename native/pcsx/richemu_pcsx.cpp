// PlayStation, through PCSX-ReARMed. A BIOS is optional: without one its built-in replacement is used.
#include <richemu_host.hpp>

#include <cstdarg>

extern "C" {
#include "frontend/cspace.h"
#include "frontend/main.h"
#include "frontend/plugin.h"
#include "frontend/plugin_lib.h"
#include "libpcsxcore/cdriso.h"
#include "libpcsxcore/cdrom-async.h"
#include "libpcsxcore/cdrom.h"
#include "libpcsxcore/misc.h"
#include "libpcsxcore/psxcounters.h"
#include "libpcsxcore/r3000a.h"
#include "libpcsxcore/sio.h"
#include "plugins/dfsound/out.h"
int richemu_pad_uses_sticks(int pad);
}

namespace {

constexpr size_t CardSize = MCD_SIZE;
constexpr size_t StateLimit = 0x480000;
bool initialized = false, pluginsOpen = false, running = false, pictureDirty = false;
std::string rejected;
constexpr int LidFrames = 120;  // games look at the lid only now and then
int lidOpen = 0;  // frames until it closes
int pictureWidth = 320, pictureHeight = 240, rawHeight = 240;

// Save states are written to memory instead of a file.
std::vector<uint8_t>* stateOut = nullptr;
const uint8_t* stateIn = nullptr;
size_t stateSize = 0, statePosition = 0;

void* stateOpen(const char*, const char*) { statePosition = 0; return &statePosition; }
int stateRead(void*, void* data, u32 size) {
  if(!stateIn || !data || statePosition + size > stateSize) return -1;
  memcpy(data, stateIn + statePosition, size);
  statePosition += size;
  return size;
}
int stateWrite(void*, const void* data, u32 size) {
  if(!stateOut || !data) return -1;
  if(stateOut->size() < statePosition + size) stateOut->resize(statePosition + size);
  memcpy(stateOut->data() + statePosition, data, size);
  statePosition += size;
  return size;
}
long stateSeek(void*, long offset, int origin) {
  statePosition = origin == SEEK_CUR ? statePosition + offset : offset;
  return (long)statePosition;
}
void stateClose(void*) {}

bool saveState(std::vector<uint8_t>& out) {
  out.clear();
  out.reserve(StateLimit);
  stateOut = &out;
  CdromFrontendId = 0;
  bool good = SaveState("state") == 0;
  stateOut = nullptr;
  return good;
}

bool loadState(const uint8_t* data, size_t size) {
  stateIn = data, stateSize = size;
  bool good = LoadState("state") == 0;
  stateIn = nullptr;
  return good;
}

int videoOpen() { return 0; }
void videoClose() {}
void videoMode(int width, int height, int, int raw, int) {
  pictureWidth = width, pictureHeight = height, rawHeight = raw;
}
void videoFlip(const void* memory, int offset, int bgr24, int x, int y, int width, int height, int) {
  // The engine reports the picture's whole area, and where in it the game draws.
  rich::width = pictureWidth, rich::height = pictureHeight;
  rich::pixels.assign((size_t)pictureWidth * pictureHeight, 0xff000000);
  pictureDirty = true;
  if(!memory) return;
  const bool enhanced = pictureHeight > rawHeight;
  const unsigned stride = 2048, mask = enhanced ? ~0u : 0xfffff;
  width = std::min(width, pictureWidth - x), height = std::min(height, pictureHeight - y);
  for(int line = 0; line < height; line++) {
    const auto source = (const uint8_t*)memory + ((offset + line * stride) & mask);
    auto target = rich::pixels.data() + (size_t)(y + line) * pictureWidth + x;
    if(bgr24) bgr888_to_xrgb8888(target, source, width);
    else bgr555_to_xrgb8888(target, source, width);
  }
  for(auto& pixel : rich::pixels) pixel |= 0xff000000;
}
void* videoMap(unsigned size) { return calloc(size, 1); }
void videoUnmap(void* memory, unsigned) { free(memory); }

void emptyCard(char* card) {
  memset(card, 0, CardSize);
  auto seal = [&](int frame) { uint8_t sum = 0; for(int i = 0; i < 127; i++) sum ^= card[frame * 128 + i]; card[frame * 128 + 127] = (char)sum; };
  card[0] = 'M', card[1] = 'C';
  seal(0);
  for(int i = 1; i < 16; i++) card[i * 128] = (char)0xa0, card[i * 128 + 8] = card[i * 128 + 9] = (char)0xff, seal(i);
  for(int i = 16; i < 36; i++) {
    memset(card + i * 128, 0xff, 4);
    card[i * 128 + 8] = card[i * 128 + 9] = (char)0xff;
    seal(i);
  }
}

// Picks a BIOS for each region from the person's folder, whatever the files are called.
void findBios() {
  for(auto& name : Config.Bios) name[0] = 0;
  const auto folder = rich::option("system");
  Config.BiosDir[0] = 0;
  if(folder.empty() || folder.size() >= sizeof(Config.BiosDir)) return;
  strcpy(Config.BiosDir, folder.c_str());
  std::error_code problem;
  for(auto& entry : std::filesystem::directory_iterator(rich::path(folder), problem)) {
    if(!entry.is_regular_file(problem) || entry.file_size(problem) != 0x80000) continue;
    const auto name = entry.path().filename().u8string();
    std::vector<uint8_t> data;
    if(name.size() >= sizeof(Config.Bios[0]) || !rich::read(entry.path(), data)) continue;
    if(memcmp(&data[1], "\x00\x08\x3c\x3f", 4) && memcmp(&data[0x12c], "PS compatible", 13)) continue;
    const char letter = data[0x7ff51] == ' ' ? (char)data[0x7ff52] : 'A';
    const int region = letter == 'J' ? PSX_REGION_JP : letter == 'E' ? PSX_REGION_EU : PSX_REGION_US;
    if(!Config.Bios[region][0]) strcpy(Config.Bios[region], (const char*)name.c_str());
  }
}

int axis(int value) { return std::clamp((value + 0x8000) >> 8, 0, 255); }

void setPads() {
  constexpr struct { int button, key; } Buttons[] = {
    {RICH_UP, DKEY_UP}, {RICH_DOWN, DKEY_DOWN}, {RICH_LEFT, DKEY_LEFT}, {RICH_RIGHT, DKEY_RIGHT}, {RICH_START, DKEY_START}, {RICH_SELECT, DKEY_SELECT},
    {RICH_A, DKEY_CIRCLE}, {RICH_B, DKEY_CROSS}, {RICH_X, DKEY_TRIANGLE}, {RICH_Y, DKEY_SQUARE}, {RICH_L, DKEY_L1}, {RICH_R, DKEY_R1},
    {RICH_L2, DKEY_L2}, {RICH_R2, DKEY_R2}, {RICH_L3, DKEY_L3}, {RICH_R3, DKEY_R3}};
  for(int i = 0; i < 2; i++) {
    const auto& pad = rich::pads[i];
    unsigned keys = 0;
    for(auto [button, key] : Buttons) if(pad.buttons[button]) keys |= 1u << key;
    if(!richemu_pad_uses_sticks(i)) {
      // Games from before the DualShock only know the direction buttons, so let the stick press those.
      if(pad.x < -0x4000) keys |= 1u << DKEY_LEFT;
      if(pad.x > 0x4000) keys |= 1u << DKEY_RIGHT;
      if(pad.y < -0x4000) keys |= 1u << DKEY_UP;
      if(pad.y > 0x4000) keys |= 1u << DKEY_DOWN;
    }
    in_keystate[i] = (unsigned short)keys;
    in_analog_left[i][0] = axis(pad.x), in_analog_left[i][1] = axis(pad.y);
    in_analog_right[i][0] = axis(pad.axes[RICH_RIGHT_X]), in_analog_right[i][1] = axis(pad.axes[RICH_RIGHT_Y]);
  }
}

bool openDisc(const std::string& path, unsigned inside) {
  cdrIsoMultidiskSelect = inside;
  set_cd_image(path.c_str());
  return ReloadCdromPlugin() >= 0 && cdra_open() >= 0 && CheckCdrom() != -1;
}

// Unlike rich::fail, leaves the game running.
int refuse(const char* message) {
  rich::error = message;
  return 0;
}

void closeLid() {
  lidOpen = 0;
  SetCdOpenCaseTime(0);
}

void shutDown() {
  running = false;
  closeLid();
  if(pluginsOpen) ClosePlugins(), pluginsOpen = false;
  if(initialized) SysClose(), initialized = false;
}

}

extern "C" {

// What the engine expects of the program around it.
int in_type[8], multitap1, multitap2, in_analog_left[8][2], in_analog_right[8][2], in_mouse[8][2], in_enable_vibration = 1;
unsigned short in_keystate[8];
void* pl_vout_buf;

struct rearmed_cbs pl_rearmed_cbs = {
  .pl_vout_open = videoOpen, .pl_vout_set_mode = videoMode, .pl_vout_flip = videoFlip, .pl_vout_close = videoClose,
  .mmap = videoMap, .munmap = videoUnmap, .gpu_state_change = gpu_state_change,
  .gpu_frame_count = &frame_counter, .gpu_hcnt = &hSyncCount,
};

void pl_frame_limit(void) { psxRegs.stop++; }  // called once per frame: makes Execute return
void pl_timing_prepare(int) {}
void pl_gun_byte2(int, unsigned char) {}
void plat_trigger_vibrate(int pad, int low, int high) {
  if(pad < 0 || pad >= RICH_MAX_PLAYERS) return;
  rich::pads[pad].strong = (uint16_t)(high * 257), rich::pads[pad].weak = low ? 0xffff : 0;
}

void out_register_none(struct out_driver* driver) {
  *driver = {"richemu", [] { return 0; }, [] {}, [] { return 0; },
             [](void* data, int bytes) { rich::pushAudio((const int16_t*)data, bytes / 4); }};
}

void SysPrintf(const char* format, ...) {
  if(!getenv("RICHEMU_LOG")) return;
  va_list arguments;
  va_start(arguments, format);
  vfprintf(stderr, format, arguments);
  va_end(arguments);
}

#if defined(_WIN32)
FILE* richemu_fopen(const char* name, const char* mode) {
  return _wfopen(rich::path(name).c_str(), std::wstring(mode, mode + strlen(mode)).c_str());
}
#endif

int rich_load(int system, const char* rom_path, const uint8_t* save, size_t save_size) {
  rich_unload();
  rich::error.clear();
  rich::sampleRate = 44100;
  if(system != RICH_PS1) return rich::fail("This engine does not run that system.");
  if(save_size && save_size != CardSize) return rich::fail("The save file for this game is damaged.");
  if(strlen(rom_path) >= MAXPATHLEN - 16) return rich::fail("The path of this game is too long. Move it to a shorter folder.");
  std::error_code problem;
  if(!std::filesystem::is_regular_file(rich::path(rom_path), problem)) return rich::fail("The game file could not be opened.");

  SaveFuncs = {stateOpen, stateRead, stateWrite, stateSeek, stateClose};
  emu_core_preinit();
  Config.PreciseExceptions = 0;
  strcpy(Config.Mcd1, "none"), strcpy(Config.Mcd2, "none");
  pl_rearmed_cbs.gpu_neon.enhancement_enable = rich::option("ps1_enhance", "false") == "true";
  if(emu_core_init() != 0) return rich::fail("The PlayStation engine could not start.");
  initialized = true;
  findBios();

  cdrIsoMultidiskSelect = 0;
  set_cd_image(rom_path);
  if(LoadPlugins() == -1) return rich::fail("The PlayStation engine could not start.");
  pluginsOpen = true;
  if(OpenPlugins(0) == -1) return rich::fail("This is not a valid game disc for the PlayStation, or a part of it is missing. Make sure that all of its files are in the same folder.");
  for(auto& type : in_type) type = PSE_PAD_TYPE_ANALOGPAD;
  CdromId[0] = CdromLabel[0] = 0;
  if(CheckCdrom() == -1) return rich::fail("This is not a valid game disc for the PlayStation, or it is damaged.");

  // An empty file name makes the engine leave the card's contents to us.
  Config.Mcd1[0] = 0;
  LoadMcd(1, Config.Mcd1), LoadMcd(2, Config.Mcd2);
  if(save_size) memcpy(Mcd1Data, save, CardSize);
  else emptyCard(Mcd1Data);

  plugin_call_rearmed_cbs();
  GPU_open(nullptr, nullptr, nullptr);
  SysReset();
  if(LoadCdromMainExe(nullptr) != 0) return rich::fail("The game on this disc could not be started. It may be damaged.");
  emu_on_new_cd(0);
  running = true;
  return 1;
}

void rich_unload(void) {
  shutDown();
  rich::clear();
}

void rich_reset(void) {
  if(!running) return;
  closeLid();
  SysReset();
  LoadCdromMainExe(nullptr);
}

void rich_run_frame(void) {
  if(!running) return;
  setPads();
  if(lidOpen && !--lidOpen) closeLid();
  psxRegs.stop = 0;
  psxCpu->Execute(&psxRegs);
  pl_rearmed_cbs.fskip_dirty = 0;
  if(rich::pixels.empty()) videoFlip(nullptr, 0, 0, 0, 0, pictureWidth, pictureHeight, 0);
  rich::aspect = 4.0 / 3.0;
  rich::frames++;
}

int rich_status(void) { return running ? 0 : 2; }
double rich_frame_rate(void) { return running ? psxGetFps() : 60; }

size_t rich_get_state(uint8_t* data, size_t capacity) {
  if(!running) return 0;
  std::vector<uint8_t> state;
  if(!saveState(state)) return 0;
  if(data && capacity >= state.size()) memcpy(data, state.data(), state.size());
  return state.size();
}

int rich_set_state(const uint8_t* data, size_t size) {
  if(running) {
    std::vector<uint8_t> before;
    if(saveState(before) && size == before.size()) {
      if(loadState(data, size)) { closeLid(); return 1; }
      loadState(before.data(), before.size());
    }
  }
  rich::error = "This save state does not match this game or this version of RichEMU.";
  return 0;
}

int rich_disc_count(void) { return running ? (int)cdrIsoMultidiskCount : 1; }

int rich_insert_disc(const char* path, int inside, int lid) {
  if(!running) return refuse("No game is running.");
  if(strlen(path) >= MAXPATHLEN - 16) return refuse("The path of this disc is too long. Move it to a shorter folder.");
  std::error_code problem;
  if(!std::filesystem::is_regular_file(rich::path(path), problem)) return refuse("The disc's file could not be opened.");
  const std::string before = GetIsoFile();
  const unsigned insideBefore = cdrIsoMultidiskSelect;
  if(!openDisc(path, inside)) {
    openDisc(before, insideBefore);
    return refuse("This is not a valid game disc for the PlayStation, or it is damaged.");
  }
  if(lid) {
    lidOpen = LidFrames;
    SetCdOpenCaseTime(-1);
  }
  LidInterrupt();  // also makes the drive read the new disc's contents list
  return 1;
}

size_t rich_get_save(uint8_t* data, size_t capacity) {
  if(!running) return 0;
  if(data && capacity >= CardSize) memcpy(data, Mcd1Data, CardSize);
  return CardSize;
}

uint32_t rich_read_memory(uint32_t address, uint8_t* data, uint32_t size) {
  // Main memory, then the scratchpad, as rcheevos expects.
  if(!running) return 0;
  uint32_t count = 0;
  for(; count < size; count++, address++) {
    if(address < 0x200000) data[count] = (uint8_t)psxRegs.ptrs.psxM[address];
    else if(address < 0x200400) data[count] = (uint8_t)psxRegs.ptrs.psxH[address - 0x200000];
    else break;
  }
  return count;
}

}
