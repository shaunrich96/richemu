// Nintendo DS, through melonDS. Needs no BIOS or firmware: melonDS brings free replacements.
// The picture is both screens, one above the other; the pointer touches the lower one.
#include "Args.h"
#include "GPU3D_Soft.h"
#include "NDS.h"
#include "NDSCart.h"
#include "SPU.h"
#include "Savestate.h"

#include <ctime>
#include <memory>

#include <richemu_host.hpp>

using namespace melonDS;

bool blowing = false;

namespace {

constexpr int Width = 256, Height = 192;
std::unique_ptr<NDS> ds;
std::string name;
bool stopped = false, held = false, touching = false;

// In the order of the DS's key bits.
constexpr int Keys[] = {RICH_A, RICH_B, RICH_SELECT, RICH_START, RICH_RIGHT, RICH_LEFT, RICH_UP, RICH_DOWN, RICH_R, RICH_L, RICH_X, RICH_Y};

void setClock() {
  std::time_t now = std::time(nullptr);
  const std::tm* local = std::localtime(&now);
  ds->RTC.SetDateTime(local->tm_year + 1900, local->tm_mon + 1, local->tm_mday, local->tm_hour, local->tm_min, local->tm_sec);
}

void start() {
  ds->Reset();
  setClock();
  ds->SetupDirectBoot(name);
  ds->Start();
  stopped = held = touching = false;
}

void sendTouch() {
  const auto& pad = rich::pads[0];
  const bool inside = pad.pointerX >= 0 && pad.pointerX < 1 && pad.pointerY >= 0.5 && pad.pointerY < 1;
  // A stroke has to begin on the lower screen, and then stays on it until it is lifted.
  if(pad.pointerPressed && !held) touching = inside;
  held = pad.pointerPressed;
  if(!held) touching = false;
  if(!touching) { ds->ReleaseScreen(); return; }
  const int x = std::clamp((int)(pad.pointerX * Width), 0, Width - 1);
  const int y = std::clamp((int)((pad.pointerY * 2 - 1) * Height), 0, Height - 1);
  ds->TouchScreen((u16)x, (u16)y);
}

bool plausible(const std::vector<uint8_t>& rom) {
  if(rom.size() < 0x200) return false;
  auto word = [&](size_t at) { uint32_t v; memcpy(&v, rom.data() + at, 4); return v; };
  // Both processors' programs must lie inside the file, and the header carries its own checksum.
  if((uint64_t)word(0x20) + word(0x2C) > rom.size() || (uint64_t)word(0x30) + word(0x3C) > rom.size() || !word(0x2C)) return false;
  uint16_t crc = 0xFFFF;
  for(size_t i = 0; i < 0x15E; i++) {
    crc ^= rom[i];
    for(int bit = 0; bit < 8; bit++) crc = crc & 1 ? crc >> 1 ^ 0xA001 : crc >> 1;
  }
  return crc == (rom[0x15E] | rom[0x15F] << 8);
}

}

void dsStopped() { stopped = true; }

extern "C" {

int rich_load(int system, const char* rom_path, const uint8_t* save, size_t save_size) {
  rich_unload();
  rich::error.clear();
  if(system != RICH_DS) return rich::fail("This engine does not run that system.");
  std::vector<uint8_t> rom;
  if(!rich::read(rich::path(rom_path), rom)) return rich::fail("The game file could not be opened.");
  if(!plausible(rom)) return rich::fail("This file is not a valid game for this system, or it is damaged.");

  NDSCart::NDSCartArgs cartArgs;
  auto cart = NDSCart::ParseROM(rom.data(), (u32)rom.size(), nullptr, std::move(cartArgs));
  if(!cart) return rich::fail("This file is not a valid game for this system, or it is damaged.");
  name = rich::path(rom_path).filename().string();

  NDSArgs args;
  args.OutputSampleRate = rich::sampleRate;
  // Fast memory works by catching access violations, which .NET also wants to do in this process.
  args.JIT = rich::option("ds_recompiler", "true") == "true" ? std::optional(JITArgs{32, true, true, false}) : std::nullopt;
  ds = std::make_unique<NDS>(std::move(args), nullptr);
  ds->SetNDSCart(std::move(cart));
  if(save_size) {
    if(save_size != ds->GetNDSSaveLength()) return rich::fail("The save file for this game is damaged.");
    ds->SetNDSSave(save, (u32)save_size);
  }
  static_cast<SoftRenderer&>(ds->GPU.GetRenderer3D()).SetThreaded(true, ds->GPU);
  rich::aspect = (double)Width / (Height * 2);
  start();
  return 1;
}

void rich_unload(void) {
  ds.reset();
  blowing = false;
  rich::clear();
}

void rich_reset(void) { if(ds) start(); }

void rich_run_frame(void) {
  if(!ds || stopped) return;
  const auto& pad = rich::pads[0];
  uint32_t keys = 0xFFF;  // a cleared bit is a pressed key
  for(size_t i = 0; i < std::size(Keys); i++) if(pad.buttons[Keys[i]]) keys &= ~(1u << i);
  ds->SetKeyMask(keys);
  sendTouch();
  blowing = pad.buttons[RICH_L3];
  if(ds->IsLidClosed() != pad.buttons[RICH_R3]) ds->SetLidClosed(pad.buttons[RICH_R3]);
  ds->RunFrame();

  rich::width = Width, rich::height = Height * 2;
  rich::pixels.resize((size_t)Width * Height * 2);
  for(int screen = 0; screen < 2; screen++) {
    const u32* source = ds->GPU.Framebuffer[ds->GPU.FrontBuffer][screen].get();
    if(source) for(int i = 0; i < Width * Height; i++) rich::pixels[screen * Width * Height + i] = source[i] | 0xff000000;
  }
  rich::frames++;

  int16_t samples[2048];
  while(int count = ds->SPU.ReadOutput(samples, 1024)) rich::pushAudio(samples, count);
}

int rich_status(void) { return !ds ? 2 : stopped ? 1 : 0; }
double rich_frame_rate(void) { return 33513982.0 / (355 * 263 * 6); }

size_t rich_get_state(uint8_t* data, size_t capacity) {
  if(!ds) return 0;
  // Writing one takes a while and the caller asks for the size first, so keep it until it is collected.
  static std::unique_ptr<Savestate> ready;
  static uint64_t frame;
  if(!ready || frame != rich::frames) {
    ready = std::make_unique<Savestate>();
    frame = rich::frames;
    if(!ds->DoSavestate(ready.get()) || ready->Error) { ready.reset(); return 0; }
  }
  const size_t size = ready->Length();
  if(data && capacity >= size) {
    memcpy(data, ready->Buffer(), size);
    ready.reset();
  }
  return size;
}

int rich_set_state(const uint8_t* data, size_t size) {
  if(ds && size > 4096) {
    std::vector<uint8_t> copy(data, data + size);
    Savestate state(copy.data(), (u32)size, false), before;
    if(!state.Error && ds->DoSavestate(&before)) {
      if(ds->DoSavestate(&state) && !state.Error) return 1;
      Savestate back(before.Buffer(), before.Length(), false);
      ds->DoSavestate(&back);
    }
  }
  rich::error = "This save state does not match this game or this version of RichEMU.";
  return 0;
}

size_t rich_get_save(uint8_t* data, size_t capacity) {
  if(!ds) return 0;
  const size_t size = ds->GetNDSSaveLength();
  if(data && size && capacity >= size) memcpy(data, ds->GetNDSSave(), size);
  return size;
}

// Addresses follow rcheevos' memory map: main memory, then the fast memory beside the main processor.
uint32_t rich_read_memory(uint32_t address, uint8_t* data, uint32_t size) {
  uint32_t count = 0;
  for(; ds && count < size; count++) {
    const uint32_t at = address + count;
    if(at < 0x400000) data[count] = ds->MainRAM[at];
    else if(at >= 0x1000000 && at < 0x1004000) data[count] = ds->ARM9.DTCM[at - 0x1000000];
    else break;
  }
  return count;
}

}
