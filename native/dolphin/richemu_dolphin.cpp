// GameCube, through Dolphin. Needs no BIOS.
//
// Dolphin runs the console on threads of its own. Each frame, rich_run_frame lets the console go until the end of the
// next field of its picture, and then holds it still again, so that everything else here can look at it safely.
#include <richemu_host.hpp>

#include "AudioCommon/Mixer.h"
#include "AudioCommon/SoundStream.h"
#include "Common/Buffer.h"
#include "Common/Config/Config.h"
#include "Common/MsgHandler.h"
#include "Common/WindowSystemInfo.h"
#include "Core/Boot/Boot.h"
#include "Core/BootManager.h"
#include "Core/Config/GraphicsSettings.h"
#include "Core/Config/MainSettings.h"
#include "Core/Config/SessionSettings.h"
#include "Core/ConfigManager.h"
#include "Core/Core.h"
#include "Core/HW/CPU.h"
#include "Core/HW/EXI/EXI.h"
#include "Core/HW/EXI/EXI_Device.h"
#include "Core/HW/GBAPad.h"
#include "Core/HW/Memmap.h"
#include "Core/HW/SI/SI_Device.h"
#include "Core/HW/VideoInterface.h"
#include "Core/Host.h"
#include "Core/System.h"
#include "DiscIO/Enums.h"
#include "DiscIO/Volume.h"
#include "InputCommon/GCPadStatus.h"
#include "UICommon/UICommon.h"
#include "VideoCommon/VideoBackendBase.h"
#include "VideoCommon/VideoConfig.h"

#include <atomic>
#include <chrono>
#include <cmath>
#include <condition_variable>
#include <span>

namespace State {
std::size_t RichEmuSave(Core::System& system, Common::UniqueBuffer<u8>& buffer);
bool RichEmuLoad(Core::System& system, std::span<u8> buffer);
}

namespace {

constexpr size_t SaveSize = 2 * 1024 * 1024;  // one memory card of 251 blocks
bool loaded, crashed;
std::string game;

std::mutex lock;  // guards everything below
std::condition_variable fieldEnded;
bool field, pictureWaiting;
std::vector<uint32_t> picture;
uint32_t pictureWidth, pictureHeight;
float pictureAspect = 4.0f / 3.0f;
u8* card;
std::vector<uint8_t> cardStart;
std::string notice;  // the last thing Dolphin wanted to tell the person
rich::Pad pads[RICH_MAX_PLAYERS];
std::atomic<double> rumble[RICH_MAX_PLAYERS];

Core::System& console() { return Core::System::GetInstance(); }

// Runs the console until the end of the next field. False if it stopped or hangs.
bool advance() {
  {
    std::lock_guard guard(lock);
    field = false;
    std::copy(std::begin(rich::pads), std::end(rich::pads), pads);
  }
  Core::SetState(console(), Core::State::Running, false);
  bool ended = false;
  for(int i = 0; i < 200 && !ended; i++) {
    std::unique_lock guard(lock);
    ended = fieldEnded.wait_for(guard, std::chrono::milliseconds(50), [] { return field; });
    guard.unlock();
    Core::HostDispatchJobs(console());
    if(Core::IsUninitialized(console())) break;
  }
  Core::SetState(console(), Core::State::Paused, false);
  return ended;
}

void prepare() {
  static bool prepared = false;
  if(prepared) return;
  prepared = true;
  UICommon::SetUserDirectory(rich::option("data", ".") + "/gamecube/");
  UICommon::CreateDirectories();
  UICommon::Init();
  Common::RegisterMsgAlertHandler([](const char*, const char* text, bool, Common::MsgType) {
    std::lock_guard guard(lock);
    notice = text;
    if(getenv("RICH_TRACE")) fprintf(stderr, "Dolphin: %s\n", text);
    return true;
  });
}

void configure(const std::string& backend) {
  using namespace Config;
  SetCurrent(MAIN_GFX_BACKEND, backend);
  SetCurrent(MAIN_AUDIO_BACKEND, std::string(BACKEND_NULLSOUND));
  SetCurrent(MAIN_AUDIO_BUFFER_SIZE, 32);
  SetCurrent(MAIN_EMULATION_SPEED, 0.0f);  // RichEMU keeps the time
  SetCurrent(MAIN_CPU_THREAD, rich::option("gamecube_dual_core") == "1");
  SetCurrent(MAIN_SKIP_IPL, true);
  SetCurrent(MAIN_TIME_TRACKING, false);
  SetCurrent(MAIN_OSD_MESSAGES, false);
  // Widescreen and 60 fps come as codes, which Dolphin only runs with this on. RichEmuWantsCode keeps out all others.
  SetCurrent(MAIN_ENABLE_CHEATS, !rich::option("gamecube_codes").empty());
  const double clock = atof(rich::option("gamecube_clock", "1").c_str());
  SetCurrent(MAIN_OVERCLOCK_ENABLE, clock > 1);
  SetCurrent(MAIN_OVERCLOCK, (float)std::clamp(clock, 1.0, 4.0));
  const auto wide = rich::option("gamecube_widescreen");
  SetCurrent(GFX_WIDESCREEN_HACK, wide == "view");  // for games without a code of their own
  SetCurrent(GFX_ASPECT_RATIO, wide.empty() ? AspectMode::Auto : AspectMode::ForceWide);
  SetCurrent(GFX_HIRES_TEXTURES, rich::option("hd_textures") == "1");
  SetCurrent(MAIN_SLOT_A, ExpansionInterface::EXIDeviceType::MemoryCard);
  SetCurrent(MAIN_SLOT_B, ExpansionInterface::EXIDeviceType::None);
  SetCurrent(MAIN_MEMORY_CARD_SIZE, 2);  // 251 blocks
  SetCurrent(SESSION_SAVE_DATA_WRITABLE, false);  // RichEMU keeps the memory card
  for(int i = 0; i < 4; i++) SetCurrent(GetInfoForSIDevice(i), SerialInterface::SIDEVICE_GC_CONTROLLER);
  SetCurrent(GFX_EFB_SCALE, std::clamp(atoi(rich::option("gamecube_scale", "1").c_str()), 1, 6));
  SetCurrent(GFX_FRAME_DUMPS_RESOLUTION_TYPE, FrameDumpResolutionType::XFBRawResolution);
  SetCurrent(GFX_SHADER_COMPILATION_MODE, ShaderCompilationMode::Synchronous);
}

bool start(const std::string& backend) {
  configure(backend);
  {
    std::lock_guard guard(lock);
    notice.clear();
    field = false;
  }
  if(!BootManager::BootCore(console(), BootParameters::GenerateFromFile(game), WindowSystemInfo())) return false;
  loaded = true;
  // The console starts running by itself.
  for(int i = 0; i < 600; i++) {
    std::unique_lock guard(lock);
    const bool running = fieldEnded.wait_for(guard, std::chrono::milliseconds(50), [] { return field; });
    guard.unlock();
    Core::HostDispatchJobs(console());
    if(running) {
      Core::SetState(console(), Core::State::Paused, false);
      return true;
    }
    if(Core::IsUninitialized(console())) break;
  }
  return false;
}

// Starts every save state: it only fits this game and this version of the engine.
struct StateStart {
  char kind[8] = {'R', 'I', 'C', 'H', 'G', 'C', '0', '1'};
  char id[8] = {};
};

StateStart stateStart() {
  StateStart start;
  SConfig::GetInstance().GetGameID().copy(start.id, sizeof(start.id));
  return start;
}

void stop() {
  if(loaded) {
    Core::Stop(console());
    Core::Shutdown(console());
  }
  loaded = crashed = false;
}

}

// What Dolphin calls because of native/patches/dolphin-host.patch.

namespace File {
std::string RichEmuSysDirectory() { return rich::option("resources", ".") + "/dolphin/"; }
}

bool RichEmuWantsCode(const char* kind, const std::string& name) {
  const auto codes = "\n" + rich::option("gamecube_codes") + "\n";
  return codes.find("\n" + std::string(kind) + ":" + name + "\n") != std::string::npos;
}

namespace Core {
void RichEmuField() {
  {
    std::lock_guard guard(lock);
    field = true;
  }
  console().GetCPU().Break();
  fieldEnded.notify_all();
}
}

namespace Pad {
GCPadStatus RichEmuStatus(int port) {
  GCPadStatus status;
  std::lock_guard guard(lock);
  const auto& pad = pads[port];
  constexpr std::pair<int, u16> Buttons[] = {{RICH_UP, PAD_BUTTON_UP}, {RICH_DOWN, PAD_BUTTON_DOWN}, {RICH_LEFT, PAD_BUTTON_LEFT},
    {RICH_RIGHT, PAD_BUTTON_RIGHT}, {RICH_A, PAD_BUTTON_A}, {RICH_B, PAD_BUTTON_B}, {RICH_X, PAD_BUTTON_X}, {RICH_Y, PAD_BUTTON_Y},
    {RICH_Z, PAD_TRIGGER_Z}, {RICH_START, PAD_BUTTON_START}};
  for(auto [button, bit] : Buttons) if(pad.buttons[button]) status.button |= bit;
  if(pad.buttons[RICH_A]) status.analogA = 0xff;
  if(pad.buttons[RICH_B]) status.analogB = 0xff;
  // A real stick reaches about 100 steps to each side.
  auto stick = [](int value) { return (u8)(128 + std::lround(std::clamp(value, -32767, 32767) / 32767.0 * 100)); };
  status.stickX = stick(pad.x), status.stickY = stick(-pad.y);
  status.substickX = stick(pad.axes[RICH_RIGHT_X]), status.substickY = stick(-pad.axes[RICH_RIGHT_Y]);
  auto trigger = [&](int axis, int button) { return (u8)(pad.buttons[button] ? 255 : std::clamp(pad.axes[axis], 0, 32767) * 255 / 32767); };
  status.triggerLeft = trigger(RICH_TRIGGER_L, RICH_L), status.triggerRight = trigger(RICH_TRIGGER_R, RICH_R);
  // The click at the bottom of the trigger.
  if(status.triggerLeft > 240) status.button |= PAD_TRIGGER_L;
  if(status.triggerRight > 240) status.button |= PAD_TRIGGER_R;
  return status;
}
void RichEmuRumble(int port, double strength) { rumble[port] = strength; }
}

void RichEmuCard(ExpansionInterface::Slot slot, u8* data, u32 size) {
  if(slot != ExpansionInterface::Slot::A) return;
  std::lock_guard guard(lock);
  card = size == SaveSize ? data : nullptr;
  if(card && cardStart.size() == size) memcpy(card, cardStart.data(), size);
}

void RichEmuPicture(const u8* data, int width, int height, int stride) {
  std::lock_guard guard(lock);
  picture.resize((size_t)width * height);
  for(int y = 0; y < height; y++) {
    auto row = (const uint32_t*)(data + (size_t)y * stride);
    for(int x = 0; x < width; x++) {
      const uint32_t color = row[x];  // red in the low byte
      picture[(size_t)y * width + x] = 0xff000000 | (color & 0xff) << 16 | (color & 0xff00) | (color >> 16 & 0xff);
    }
  }
  pictureWidth = width, pictureHeight = height, pictureWaiting = true;
}

namespace VideoCommon {
void RichEmuAspect(float aspect) {
  std::lock_guard guard(lock);
  if(aspect > 0) pictureAspect = aspect;
}
}

// Calls that Dolphin makes to its front end.
std::vector<std::string> Host_GetPreferredLocales() { return {}; }
bool Host_UIBlocksControllerState() { return false; }
bool Host_RendererHasFocus() { return true; }
bool Host_RendererHasFullFocus() { return true; }
bool Host_RendererIsFullscreen() { return false; }
bool Host_TASInputHasFocus() { return false; }
void Host_Message(HostMessageID) {}
void Host_PPCSymbolsChanged() {}
void Host_PPCBreakpointsChanged() {}
void Host_RequestRenderWindowSize(int, int) {}
void Host_UpdateDisasmDialog() {}
void Host_JitCacheInvalidation() {}
void Host_JitProfileDataWiped() {}
void Host_UpdateTitle(const std::string&) {}
void Host_YieldToUI() {}
void Host_TitleChanged() {}
void Host_UpdateDiscordClientID(const std::string&) {}
bool Host_UpdateDiscordPresenceRaw(const std::string&, const std::string&, const std::string&, const std::string&, const std::string&,
  const std::string&, int64_t, int64_t, int, int) { return false; }
std::unique_ptr<GBAHostInterface> Host_CreateGBAHost(std::weak_ptr<HW::GBA::Core>) { return nullptr; }

extern "C" {

int rich_load(int system, const char* rom_path, const uint8_t* save, size_t save_size) {
  const std::string file = rom_path;  // may point at our own copy
  rich_unload();
  rich::error.clear();
  if(system != RICH_GAMECUBE) return rich::fail("This engine does not run that system.");
  if(save_size && save_size != SaveSize) return rich::fail("The save file for this game is damaged.");
  std::error_code problem;
  if(!std::filesystem::is_regular_file(rich::path(file), problem)) return rich::fail("The game file could not be opened.");
  prepare();
  const auto disc = DiscIO::CreateVolume(file);
  if(!disc) return rich::fail("This is not a valid game disc for the GameCube.");
  if(disc->GetVolumeType() != DiscIO::Platform::GameCubeDisc) return rich::fail("This is a Wii game. RichEMU runs GameCube games.");

  game = file;
  {
    std::lock_guard guard(lock);
    cardStart.assign(save, save + save_size);
    pictureWaiting = false;
    notice.clear();
  }
  const auto wanted = rich::option("gamecube_graphics");
  std::vector<std::string> backends = {"Vulkan"};
#if defined(_WIN32)
  backends.push_back("D3D11");  // for computers without Vulkan
#endif
  if(!wanted.empty()) backends = {wanted};
  for(const auto& backend : backends) {
    if(start(backend)) return 1;
    stop();
  }
  std::lock_guard guard(lock);
  return rich::fail("This game could not be started. Updating the graphics driver may help." + (notice.empty() ? "" : " (" + notice + ")"));
}

void rich_unload(void) {
  stop();
  for(auto& strength : rumble) strength = 0;
  rich::clear();
}

void rich_reset(void) {
  if(!loaded) return;
  // Like switching the console off and on. The button on the console only asks the game to restart.
  std::vector<uint8_t> save(rich_get_save(nullptr, 0));
  rich_get_save(save.data(), save.size());
  const std::string file = game;
  std::vector<rich::Pad> held(std::begin(rich::pads), std::end(rich::pads));
  if(!rich_load(RICH_GAMECUBE, file.c_str(), save.data(), save.size())) return;
  std::copy(held.begin(), held.end(), rich::pads);
}

void rich_run_frame(void) {
  if(!loaded || crashed) return;
  if(!advance()) {
    crashed = true;
    std::lock_guard guard(lock);
    rich::error = notice.empty() ? "The game stopped responding." : notice;
    return;
  }
  static double owed = 0;
  owed += 48000 / rich_frame_rate();
  std::vector<int16_t> samples((size_t)owed * 2);
  owed -= (double)(samples.size() / 2);
  if(auto* stream = console().GetSoundStream()) stream->GetMixer()->Mix(samples.data(), samples.size() / 2);
  rich::pushAudio(samples.data(), samples.size() / 2);
  for(int port = 0; port < RICH_MAX_PLAYERS; port++)
    rich::pads[port].strong = rich::pads[port].weak = (uint16_t)(std::clamp(rumble[port].load(), 0.0, 1.0) * 65535);
  std::lock_guard guard(lock);
  rich::frames++;
  rich::aspect = pictureAspect;
  if(pictureWaiting) std::swap(rich::pixels, picture), rich::width = pictureWidth, rich::height = pictureHeight, pictureWaiting = false;
}

int rich_status(void) { return loaded && !crashed ? 0 : 2; }

double rich_frame_rate(void) {
  const double rate = loaded ? console().GetVideoInterface().GetTargetRefreshRate() : 0;
  return rate > 40 && rate < 70 ? rate : 59.94;
}

size_t rich_get_state(uint8_t* data, size_t capacity) {
  static Common::UniqueBuffer<u8> buffer;
  if(!loaded || crashed) return 0;
  size_t size;
  {
    const Core::CPUThreadGuard guard(console());
    size = State::RichEmuSave(console(), buffer);
  }
  if(!size) return 0;
  const auto start = stateStart();
  if(data && capacity >= sizeof(start) + size) memcpy(data, &start, sizeof(start)), memcpy(data + sizeof(start), buffer.data(), size);
  return sizeof(start) + size;
}

int rich_set_state(const uint8_t* data, size_t size) {
  if(!loaded || crashed) return 0;
  const auto start = stateStart();
  rich::error = "This save state does not match this game or this version of RichEMU.";
  if(size <= sizeof(start) || memcmp(data, &start, sizeof(start))) return 0;
  const Core::CPUThreadGuard guard(console());
  Common::UniqueBuffer<u8> before;
  const size_t kept = State::RichEmuSave(console(), before);
  std::vector<uint8_t> copy(data + sizeof(start), data + size);
  const bool good = State::RichEmuLoad(console(), copy);
  if(!good) State::RichEmuLoad(console(), std::span(before.data(), kept));  // it may have been loaded halfway
  return good;
}

size_t rich_get_save(uint8_t* data, size_t capacity) {
  std::lock_guard guard(lock);
  if(!loaded || !card) return 0;
  if(data && capacity >= SaveSize) memcpy(data, card, SaveSize);
  return SaveSize;
}

uint32_t rich_read_memory(uint32_t address, uint8_t* data, uint32_t size) {
  if(!loaded) return 0;
  auto& memory = console().GetMemory();
  if(address >= memory.GetRamSizeReal()) return 0;
  size = std::min<uint32_t>(size, memory.GetRamSizeReal() - address);
  memcpy(data, memory.GetRAM() + address, size);
  return size;
}

}
