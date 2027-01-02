// Game Boy, Game Boy Color and Game Boy Advance, through mGBA. Needs no BIOS: mGBA has its own replacement.
#include <mgba/core/blip_buf.h>
#include <mgba/core/core.h>
#include <mgba/core/log.h>
#include <mgba/internal/gb/gb.h>
#include <mgba/internal/gba/gba.h>
#include <mgba-util/vfs.h>

#include <richemu_host.hpp>

namespace {

mCore* core = nullptr;
int console = -1;
std::vector<uint8_t> rom;
std::vector<color_t> screen;
bool shaking = false;

// A second console that runs a little ahead of the first, for showing early what the game will draw. See "run_ahead" in richemu_core.h.
mCore* ahead = nullptr;
std::vector<color_t> aheadScreen;
std::vector<uint8_t> aheadState;

void quiet(mLogger*, int, mLogLevel, const char* format, va_list arguments) {
  if(getenv("RICHEMU_LOG")) vfprintf(stderr, format, arguments), fputc('\n', stderr);
}
mLogger logger = {quiet, nullptr};
mRumble rumble = {[](mRumble*, int on) { if(on) shaking = true; }};
mRumble noRumble = {[](mRumble*, int) {}};

// In the order of the bits the consoles use.
constexpr int Keys[] = {RICH_A, RICH_B, RICH_SELECT, RICH_START, RICH_RIGHT, RICH_LEFT, RICH_UP, RICH_DOWN, RICH_R, RICH_L};

mCore* start(mPlatform platform, std::vector<color_t>& picture, const void* save, size_t saveSize, mRumble* motor) {
  auto made = mCoreCreate(platform);
  made->init(made);
  mCoreInitConfig(made, nullptr);
  mCoreConfigSetDefaultIntValue(&made->config, "sgb.borders", 0);
  mCoreConfigSetDefaultIntValue(&made->config, "volume", 0x100);
  mCoreLoadConfig(made);
  picture.assign(256 * 224, 0);
  made->setVideoBuffer(made, picture.data(), 256);
  made->setAudioBufferSize(made, 2048);
  if(made->loadROM(made, VFileFromConstMemory(rom.data(), rom.size()))) {
    made->loadSave(made, VFileMemChunk(save, saveSize));
    made->setPeripheral(made, mPERIPH_RUMBLE, motor);
    made->reset(made);
    return made;
  }
  mCoreConfigDeinit(&made->config);
  made->deinit(made);
  return nullptr;
}

void stop(mCore*& used) {
  if(!used) return;
  used->unloadROM(used);
  mCoreConfigDeinit(&used->config);
  used->deinit(used);
  used = nullptr;
}

// States leave out what is in the cartridge's save memory.
void copySaveMemory() {
  if(console == RICH_GBA) {
    auto& from = ((GBA*)core->board)->memory.savedata;
    auto& to = ((GBA*)ahead->board)->memory.savedata;
    if(from.data && to.data && from.type == to.type) memcpy(to.data, from.data, GBASavedataSize(&from));
  } else {
    auto from = (GB*)core->board, to = (GB*)ahead->board;
    if(from->memory.sram && to->memory.sram && from->sramSize == to->sramSize) memcpy(to->memory.sram, from->memory.sram, from->sramSize);
  }
}

// Returns whether aheadScreen holds the picture the game will show in that many frames if the buttons stay as they are.
bool lookAhead(int frames, uint32_t keys) {
  if(!ahead) {
    void* save = nullptr;
    size_t size = core->savedataClone(core, &save);
    ahead = start(core->platform(core), aheadScreen, save, size, &noRumble);
    free(save);
    if(!ahead) return false;
  }
  aheadState.resize(core->stateSize(core));
  if(!core->saveState(core, aheadState.data()) || !ahead->loadState(ahead, aheadState.data())) return false;
  copySaveMemory();
  ahead->setKeys(ahead, keys);
  while(frames--) ahead->runFrame(ahead);
  blip_clear(ahead->getAudioChannel(ahead, 0)), blip_clear(ahead->getAudioChannel(ahead, 1));
  return true;
}

bool readByte(uint32_t address, uint8_t& value) {
  // Addresses follow rcheevos' console memory maps.
  if(console == RICH_GBA) {
    if(address < 0x8000) value = (uint8_t)core->busRead8(core, 0x03000000 + address);
    else if(address < 0x48000) value = (uint8_t)core->busRead8(core, 0x02000000 + address - 0x8000);
    else if(address < 0x58000) value = (uint8_t)core->busRead8(core, 0x0E000000 + address - 0x48000);
    else return false;
    return true;
  }
  if(address >= 0x10000) {
    // Past the 64 KB the processor sees come the color model's other work RAM banks.
    uint32_t extra = address - 0x10000;
    if(console != RICH_GBC || extra >= 0x6000) return false;
    value = (uint8_t)core->rawRead8(core, 0xD000 + (extra & 0xFFF), 2 + (extra >> 12));
    return true;
  }
  // Registers change when they are read, and achievements never need them.
  if(address >= 0xD000 && address < 0xE000) value = (uint8_t)core->rawRead8(core, address, 1);
  else value = (uint8_t)core->rawRead8(core, address, -1);
  return true;
}

}

extern "C" {

int rich_load(int system, const char* rom_path, const uint8_t* save, size_t save_size) {
  rich_unload();
  rich::error.clear();
  if(system != RICH_GB && system != RICH_GBC && system != RICH_GBA) return rich::fail("This engine does not run that system.");
  if(!rich::read(rich::path(rom_path), rom)) return rich::fail("The game file could not be opened.");
  mLogSetDefaultLogger(&logger);

  const mPlatform platform = system == RICH_GBA ? mPLATFORM_GBA : mPLATFORM_GB;
  auto file = VFileFromConstMemory(rom.data(), rom.size());
  if(rom.size() < 0x150 || mCoreIsCompatible(file) != platform) {
    file->close(file);
    return rich::fail("This file is not a valid game for this system, or it is damaged.");
  }
  // The smallest save any of these cartridges has is 512 bytes.
  if(save_size && save_size < 512) {
    file->close(file);
    return rich::fail("The save file for this game is damaged.");
  }

  file->close(file);
  core = start(platform, screen, save, save_size, &rumble);
  if(!core) return rich::fail("The game could not be loaded.");
  console = system;
  for(int side = 0; side < 2; side++) blip_set_rates(core->getAudioChannel(core, side), core->frequency(core), rich::sampleRate);
  return 1;
}

void rich_unload(void) {
  stop(ahead);
  stop(core);
  console = -1;
  rom.clear();
  rich::clear();
}

void rich_reset(void) { if(core) core->reset(core); }

void rich_run_frame(void) {
  if(!core) return;
  uint32_t keys = 0;
  for(size_t i = 0; i < std::size(Keys); i++) if(rich::pads[0].buttons[Keys[i]]) keys |= 1u << i;
  core->setKeys(core, keys);
  shaking = false;
  core->runFrame(core);
  rich::pads[0].strong = rich::pads[0].weak = shaking ? 0xC000 : 0;

  const int early = std::clamp(atoi(rich::option("run_ahead", "0").c_str()), 0, RICH_MAX_RUN_AHEAD);
  const auto& shown = early && lookAhead(early, keys) ? aheadScreen : screen;

  unsigned width, height;
  core->desiredVideoDimensions(core, &width, &height);
  rich::pixels.resize((size_t)width * height);
  for(unsigned y = 0; y < height; y++)
    for(unsigned x = 0; x < width; x++) {
      uint32_t color = shown[y * 256 + x];  // red in the low byte
      rich::pixels[y * width + x] = 0xff000000 | (color & 0xff) << 16 | (color & 0xff00) | (color >> 16 & 0xff);
    }
  rich::width = width, rich::height = height;
  rich::aspect = (double)width / height;
  rich::frames++;

  int16_t samples[4096];
  auto left = core->getAudioChannel(core, 0), right = core->getAudioChannel(core, 1);
  while(int count = std::min(blip_samples_avail(left), 2048)) {
    blip_read_samples(left, samples, count, 1);
    blip_read_samples(right, samples + 1, count, 1);
    rich::pushAudio(samples, count);
  }
}

int rich_status(void) { return core ? 0 : 2; }
double rich_frame_rate(void) { return core ? (double)core->frequency(core) / core->frameCycles(core) : 60; }

size_t rich_get_state(uint8_t* data, size_t capacity) {
  if(!core) return 0;
  const size_t size = core->stateSize(core);
  if(data && capacity >= size && !core->saveState(core, data)) return 0;
  return size;
}

int rich_set_state(const uint8_t* data, size_t size) {
  if(core && size == core->stateSize(core)) {
    std::vector<uint8_t> before(size);
    core->saveState(core, before.data());
    if(core->loadState(core, data)) return 1;
    core->loadState(core, before.data());
  }
  rich::error = "This save state does not match this game or this version of RichEMU.";
  return 0;
}

size_t rich_get_save(uint8_t* data, size_t capacity) {
  if(!core) return 0;
  void* save = nullptr;
  const size_t size = core->savedataClone(core, &save);
  if(data && save && capacity >= size) memcpy(data, save, size);
  free(save);
  return size;
}

uint32_t rich_read_memory(uint32_t address, uint8_t* data, uint32_t size) {
  uint32_t count = 0;
  while(core && count < size && readByte(address + count, data[count])) count++;
  return count;
}

}
