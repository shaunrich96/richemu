// Sega Saturn, through Ymir. Needs the console's own BIOS, which the person supplies.
#include <richemu_host.hpp>

#include <ymir/db/game_db.hpp>
#include <ymir/db/ipl_db.hpp>
#include <ymir/db/rom_cart_db.hpp>
#include <ymir/ymir.hpp>

namespace {

using namespace ymir;
constexpr size_t SaveSize = 0x8000;
std::unique_ptr<Saturn> saturn;

void onFrame(uint32* pixels, uint32 width, uint32 height, void*) {
  rich::width = width, rich::height = height;
  rich::pixels.resize((size_t)width * height);
  for(size_t i = 0; i < rich::pixels.size(); i++) {
    const uint32_t color = pixels[i];  // red in the low byte
    rich::pixels[i] = 0xff000000 | (color & 0xff) << 16 | (color & 0xff00) | (color >> 16 & 0xff);
  }
}

void onSample(sint16 left, sint16 right, void*) {
  const int16_t samples[] = {left, right};
  rich::pushAudio(samples, 1);
}

void onPad(peripheral::PeripheralReport& report, void* context) {
  using peripheral::Button;
  const auto& pad = *(const rich::Pad*)context;
  constexpr std::pair<int, Button> Buttons[] = {
    {RICH_UP, Button::Up}, {RICH_DOWN, Button::Down}, {RICH_LEFT, Button::Left}, {RICH_RIGHT, Button::Right}, {RICH_START, Button::Start},
    {RICH_A, Button::A}, {RICH_B, Button::B}, {RICH_C, Button::C}, {RICH_X, Button::X}, {RICH_Y, Button::Y}, {RICH_Z, Button::Z},
    {RICH_L, Button::L}, {RICH_R, Button::R}};
  auto released = (uint16)Button::All;
  for(auto [button, bit] : Buttons) if(pad.buttons[button]) released &= ~(uint16)bit;
  if(report.type == peripheral::PeripheralType::AnalogPad) {
    auto byte = [](int value) { return (uint8)std::clamp((value + 0x8000) >> 8, 0, 255); };
    auto trigger = [&](int axis, int button) { return (uint8)std::max(std::clamp(pad.axes[axis] >> 7, 0, 255), pad.buttons[button] ? 255 : 0); };
    auto& analog = report.report.analogPad;
    analog.buttons = (Button)released, analog.analog = true;
    analog.x = byte(pad.x), analog.y = byte(pad.y);
    analog.l = trigger(RICH_TRIGGER_L, RICH_L), analog.r = trigger(RICH_TRIGGER_R, RICH_R);
    return;
  }
  // The normal pad has no stick, so let ours press the direction buttons.
  if(pad.x < -0x4000) released &= ~(uint16)Button::Left;
  if(pad.x > 0x4000) released &= ~(uint16)Button::Right;
  if(pad.y < -0x4000) released &= ~(uint16)Button::Up;
  if(pad.y > 0x4000) released &= ~(uint16)Button::Down;
  report.report.controlPad.buttons = (Button)released;
}

struct Bios { std::vector<uint8_t> data; db::SystemRegion region; int version; };

// Known BIOS files are recognized by their contents; any other one only by a name that says what it is.
bool findBios(db::SystemRegion wanted, std::vector<uint8_t>& best) {
  int bestScore = -1;
  std::error_code problem;
  for(auto& entry : std::filesystem::directory_iterator(rich::path(rich::option("system")), problem)) {
    if(!entry.is_regular_file(problem) || entry.file_size(problem) != sys::kIPLSize) continue;
    std::vector<uint8_t> data;
    if(!rich::read(entry.path(), data)) continue;
    int score;
    if(auto info = db::GetIPLROMInfo(CalcHash128(data.data(), data.size()))) {
      score = 10 + (info->variant == db::SystemVariant::Saturn) * 2 + (info->region == wanted || info->regionFree) * 4;
    } else {
      auto name = entry.path().filename().string();
      for(auto& c : name) c = (char)tolower((unsigned char)c);
      if(name.find("saturn") == name.npos && name.find("sega_101") == name.npos && name.find("mpr-17933") == name.npos) continue;
      score = 1;
    }
    if(score > bestScore) bestScore = score, best = std::move(data);
  }
  return bestScore >= 0;
}

bool findCartridge(const db::ROMCartInfo& wanted, std::vector<uint8_t>& data) {
  std::error_code problem;
  for(auto& entry : std::filesystem::directory_iterator(rich::path(rich::option("system")), problem))
    if(entry.is_regular_file(problem) && entry.file_size(problem) == cart::kROMCartSize && rich::read(entry.path(), data)
       && CalcHash128(data.data(), data.size()) == wanted.hash) return true;
  return false;
}

// A save state is the engine's own structure in memory; only two of its members live outside of it.
using savestate::SaveState;
static_assert(std::is_trivially_copyable_v<savestate::SchedulerSaveState> && std::is_trivially_copyable_v<savestate::SystemSaveState>
  && std::is_trivially_copyable_v<savestate::SH2SaveState> && std::is_trivially_copyable_v<savestate::VDPSaveState>
  && std::is_trivially_copyable_v<savestate::SCSPSaveState> && std::is_trivially_copyable_v<savestate::CDInterfaceSaveState>
  && std::is_trivially_copyable_v<savestate::CDBlockSaveState> && std::is_trivially_copyable_v<savestate::SH1SaveState>
  && std::is_trivially_copyable_v<savestate::YGRSaveState> && std::is_trivially_copyable_v<savestate::CDDriveSaveState>);

struct Header { char name[16] = "YMIR 0.4.3"; uint64_t structure = sizeof(SaveState), cartridge = 0, report = 0; };

template<typename Visitor> void eachPart(SaveState& state, Visitor visit) {
  auto base = (uint8_t*)&state;
  auto skip = [&](auto& vector) {
    const size_t start = (uint8_t*)&vector - base;
    return std::pair{start, start + sizeof(vector)};
  };
  auto first = skip(state.scu.cartData), second = skip(state.smpc.intback.report);
  visit(base, first.first);
  visit(base + first.second, second.first - first.second);
  visit(base + second.second, sizeof(SaveState) - second.second);
}

std::unique_ptr<SaveState> capture() {
  auto state = std::make_unique<SaveState>();
  saturn->SaveState(*state);
  return state;
}

}

extern "C" {

int rich_load(int system, const char* rom_path, const uint8_t* save, size_t save_size) {
  rich_unload();
  rich::error.clear();
  rich::sampleRate = (int)scsp::kAudioFreq;
  if(system != RICH_SATURN) return rich::fail("This engine does not run that system.");
  if(save_size && save_size != SaveSize) return rich::fail("The save file for this game is damaged.");

  media::Disc disc;
  std::string reason;
  const auto file = rich::path(rom_path);
  std::error_code problem;
  if(!std::filesystem::is_regular_file(file, problem)) return rich::fail("The game file could not be opened.");
  if(!media::LoadDisc(file, disc, false, [&](media::MessageType type, std::string message) { if(type == media::MessageType::Error) reason = message; }))
    return rich::fail("This is not a valid game disc for the Saturn, or a part of it is missing. Make sure that all of its files are in the same folder." + (reason.empty() ? "" : " (" + reason + ")"));
  if(!disc.header.IsValid()) return rich::fail("This is not a valid game disc for the Saturn, or it is damaged.");
  const auto areas = BitmaskEnum(disc.header.compatAreaCode);
  const bool japanese = areas.AnyOf(media::AreaCode::Japan) && !areas.AnyOf(media::AreaCode::NorthAmerica) && !areas.AnyOf(media::AreaCode::EuropePAL);
  const bool european = areas.AnyOf(media::AreaCode::EuropePAL) && !areas.AnyOf(media::AreaCode::NorthAmerica) && !areas.AnyOf(media::AreaCode::Japan);
  const bool analog = BitmaskEnum(disc.header.compatPeripherals).AnyOf(media::PeripheralCode::ControlPad3D | media::PeripheralCode::AnalogPad);
  const auto product = disc.header.productNumber;

  std::vector<uint8_t> bios;
  if(!findBios(japanese ? db::SystemRegion::JP : db::SystemRegion::US_EU, bios))
    return rich::fail("Saturn games need the console's BIOS. Put your Saturn BIOS file (512 KB) in the BIOS folder and try again.");

  saturn = std::make_unique<Saturn>();
  saturn->LoadIPL(std::span<uint8, sys::kIPLSize>(bios.data(), sys::kIPLSize));
  saturn->configuration.system.videoStandard = european ? core::config::sys::VideoStandard::PAL : core::config::sys::VideoStandard::NTSC;
  saturn->VDP.SetSoftwareRenderCallback({nullptr, onFrame});
  saturn->SCSP.SetSampleCallback({nullptr, onSample});

  // Without this the console thinks its battery ran out, and asks for the time and language before every game.
  smpc::PersistentSMPCData clock;
  saturn->SMPC.SavePersistentData(clock);
  clock.SMEM = {}, clock.STE = true;
  saturn->SMPC.LoadPersistentData(clock);

  bup::BackupMemory memory;
  memory.CreateInMemory(bup::BackupMemorySize::_256Kbit);
  if(save_size) for(uint32 i = 0; i < SaveSize; i++) memory.WriteByte(i << 1 | 1, save[i]);
  saturn->mem.SetInternalBackupRAM(std::move(memory));

  saturn->LoadDisc(std::move(disc));
  if(auto info = db::GetGameInfo(product, saturn->GetDiscHash())) {
    std::vector<uint8_t> rom;
    switch(info->GetCartridge()) {
    case db::Cartridge::DRAM8Mbit: saturn->InsertCartridge<cart::DRAM8MbitCartridge>(); break;
    case db::Cartridge::DRAM32Mbit: saturn->InsertCartridge<cart::DRAM32MbitCartridge>(); break;
    case db::Cartridge::DRAM48Mbit: saturn->InsertCartridge<cart::DRAM48MbitCartridge>(); break;
    case db::Cartridge::ROM_KOF95: case db::Cartridge::ROM_Ultraman:
      if(!findCartridge(info->GetCartridge() == db::Cartridge::ROM_KOF95 ? db::kKOF95ROMInfo : db::kUltramanROMInfo, rom))
        return rich::fail("This game came with a cartridge that it can't run without. Put a file with that cartridge's contents (2 MB) in the BIOS folder and try again.");
      saturn->InsertCartridge<cart::ROMCartridge>()->LoadROM(rom);
      break;
    default: break;
    }
  }
  auto connect = [&](peripheral::PeripheralPort& port, rich::Pad& pad) {
    port.SetPeripheralReportCallback({&pad, onPad});
    if(analog) port.ConnectAnalogPad(); else port.ConnectControlPad();
  };
  connect(saturn->SMPC.GetPeripheralPort1(), rich::pads[0]);
  connect(saturn->SMPC.GetPeripheralPort2(), rich::pads[1]);
  saturn->Reset(true);
  return 1;
}

void rich_unload(void) {
  saturn.reset();
  rich::clear();
}

void rich_reset(void) { if(saturn) saturn->Reset(true); }

void rich_run_frame(void) {
  if(!saturn) return;
  saturn->RunFrame();
  rich::aspect = 4.0 / 3.0;
  rich::frames++;
}

int rich_status(void) { return saturn ? 0 : 2; }
double rich_frame_rate(void) {
  // Dot clock / (dots per line * lines): 28.63636 MHz / 1820 / 263, and 28.4375 MHz / 1820 / 313.
  return saturn && saturn->GetVideoStandard() == core::config::sys::VideoStandard::PAL ? 49.92 : 59.826;
}

size_t rich_get_state(uint8_t* data, size_t capacity) {
  if(!saturn) return 0;
  auto state = capture();
  Header header;
  header.cartridge = state->scu.cartData.size(), header.report = state->smpc.intback.report.size();
  size_t size = sizeof(header) + header.cartridge + header.report;
  eachPart(*state, [&](uint8_t*, size_t part) { size += part; });
  if(!data || capacity < size) return size;
  auto put = [&](const void* from, size_t part) { memcpy(data, from, part); data += part; };
  put(&header, sizeof(header));
  eachPart(*state, put);
  put(state->scu.cartData.data(), header.cartridge);
  put(state->smpc.intback.report.data(), header.report);
  return size;
}

int rich_set_state(const uint8_t* data, size_t size) {
  const Header expected;
  Header header;
  auto state = saturn ? capture() : nullptr;
  size_t needed = sizeof(header);
  if(state) eachPart(*state, [&](uint8_t*, size_t part) { needed += part; });
  if(state && size >= needed) {
    memcpy(&header, data, sizeof(header));
    if(!memcmp(header.name, expected.name, sizeof(header.name)) && header.structure == expected.structure
       && header.cartridge == state->scu.cartData.size() && header.report <= 4096 && size == needed + header.cartridge + header.report) {
      data += sizeof(header);
      auto take = [&](void* to, size_t part) { memcpy(to, data, part); data += part; };
      eachPart(*state, take);
      state->smpc.intback.report.resize(header.report);
      take(state->scu.cartData.data(), header.cartridge);
      take(state->smpc.intback.report.data(), header.report);
      if(saturn->LoadState(*state)) return 1;
    }
  }
  rich::error = "This save state does not match this game or this version of RichEMU.";
  return 0;
}

size_t rich_get_save(uint8_t* data, size_t capacity) {
  if(!saturn) return 0;
  auto save = saturn->mem.GetInternalBackupRAM().ReadAll();
  if(data && capacity >= save.size()) memcpy(data, save.data(), save.size());
  return save.size();
}

uint32_t rich_read_memory(uint32_t address, uint8_t* data, uint32_t size) {
  // Low work RAM, then high work RAM, as rcheevos expects.
  uint32_t count = 0;
  for(; saturn && count < size && address < 0x200000; count++, address++)
    data[count] = address < 0x100000 ? saturn->mem.WRAMLow[address] : saturn->mem.WRAMHigh[address - 0x100000];
  return count;
}

}
