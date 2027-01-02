// RichEMU's interface to PCSX2: starts the console on a thread of its own, lets it go one frame at a time, and hands
// over pictures, sound and buttons. It stands where PCSX2 has its window.
#include "common/Console.h"
#include "common/Error.h"
#include "common/FileSystem.h"
#include "common/MemorySettingsInterface.h"
#include "common/Path.h"
#include "common/Threading.h"

#include "pcsx2/PrecompiledHeader.h"

#include "pcsx2/CDVD/CDVDcommon.h"
#include "pcsx2/GS.h"
#include "pcsx2/Host.h"
#include "pcsx2/ImGui/ImGuiManager.h"
#include "pcsx2/MTGS.h"
#include "pcsx2/Memory.h"
#include "pcsx2/SIO/Memcard/MemoryCardFile.h"
#include "pcsx2/SIO/Pad/Pad.h"
#include "pcsx2/SIO/Pad/PadDualshock2.h"
#include "pcsx2/VMManager.h"
#include "pcsx2/ps2/BiosTools.h"

#include "richemu_host.hpp"

#include <chrono>
#include <condition_variable>
#include <functional>
#include <sstream>

namespace files = std::filesystem;
using namespace std::chrono_literals;

namespace {

MemorySettingsInterface settings;
bool isPrepared = false;

std::mutex pictureLock;
std::vector<uint32_t> fresh; // the newest picture, written by the graphics thread
uint32_t freshWidth = 0, freshHeight = 0;
double freshAspect = 4.0 / 3;
bool isFresh = false;

// The console runs on a thread of its own. It stops at the start of each vertical blank until the next frame is asked for,
// which is also when it does what other calls want of it.
Threading::Thread consoleThread;
std::mutex frameLock;
std::condition_variable frameChanged;
bool frameAsked = false, isStarted = false, isQuitting = false;
int status = 0;
std::function<void()> task;
std::string problem; // why the console did not start

std::string text(const files::path& path) {
  auto utf8 = path.u8string();
  return {utf8.begin(), utf8.end()};
}

// The console's own programs, which only the person can supply. PCSX2 keeps the clock and settings in files next to them,
// so it works on a copy.
bool findBios(const files::path& folder) {
  std::error_code failure;
  auto system = rich::path(rich::option("system"));
  auto target = folder / "bios";
  for(auto& place : {system / "ps2", system}) {
    std::vector<files::path> found;
    for(auto& entry : files::directory_iterator(place, failure)) {
      auto size = entry.is_regular_file(failure) ? entry.file_size(failure) : 0;
      u32 version, region;
      std::string description, zone;
      // Every retail console's is 4 MB; the limits leave room for odd ones and keep out the other consoles' files.
      if(size >= 1 << 20 && size <= 8 << 20 && IsBIOS(text(entry.path()).c_str(), version, description, region, zone)) found.push_back(entry.path());
    }
    if(found.empty()) continue;
    std::sort(found.begin(), found.end());
    auto source = found.front(), copy = target / source.filename();
    files::copy_file(source, copy, files::copy_options::update_existing, failure);
    // The parts that only some games need lie beside it.
    for(auto extension : {".rom1", ".rom2", ".erom"}) {
      auto part = source;
      part.replace_extension(extension);
      if(files::exists(part, failure)) files::copy_file(part, target / part.filename(), files::copy_options::update_existing, failure);
    }
    if(!files::exists(copy, failure)) return false;
    settings.SetStringValue("Filenames", "BIOS", text(source.filename()).c_str());
    return true;
  }
  return false;
}

bool prepare(const files::path& folder) {
  EmuFolders::AppRoot = EmuFolders::DataRoot = text(folder);
  EmuFolders::Resources = text(rich::path(rich::option("resources")) / "pcsx2");
  EmuFolders::Settings = text(folder / "inis");
  if(!isPrepared) {
    const char* reason = nullptr;
    if(!VMManager::PerformEarlyHardwareChecks(&reason)) {
      problem = reason ? reason : "This processor is too old for PlayStation 2 games.";
      return false;
    }
    static auto font = FileSystem::ReadBinaryFile(Path::Combine(EmuFolders::Resources, "fonts/Roboto-Regular.ttf").c_str());
    if(!font) {
      problem = "RichEMU's PlayStation 2 files are missing. Install RichEMU again.";
      return false;
    }
    ImGuiManager::FontInfo info{};
    info.data = *font;
    ImGuiManager::SetFonts({info});
    Host::Internal::SetBaseSettingsLayer(&settings);
    isPrepared = true;
  }
  VMManager::SetDefaultSettings(settings, true, true, true, true, true);
  settings.SetBoolValue("InputSources", "SDL", false);
  settings.SetBoolValue("InputSources", "XInput", false);
  settings.SetBoolValue("InputSources", "DInput", false);
  settings.ClearSection("Hotkeys");
  for(int port = 0; port < 2; port++) {
    Pad::ClearPortBindings(settings, port);
    settings.SetStringValue(port ? "Pad2" : "Pad1", "Type", "DualShock2");
  }
  settings.SetBoolValue("EmuCore", "InhibitScreensaver", false);
  settings.SetBoolValue("EmuCore", "EnableDiscordPresence", false);
  settings.SetBoolValue("EmuCore", "EnableFastBoot", true);
  settings.SetStringValue("SPU2/Output", "Backend", "Null"); // sound leaves through Host::OnSound
  settings.SetStringValue("SPU2/Output", "SyncMode", "Disabled");
  settings.SetFloatValue("EmuCore/GS", "upscale_multiplier", (float)std::clamp(std::atoi(rich::option("ps2_scale", "2").c_str()), 1, 8));
  settings.SetBoolValue("EmuCore/GS", "VsyncEnable", false);
  settings.SetFloatValue("Framerate", "NominalScalar", 0); // RichEMU sets the pace
  settings.SetBoolValue("EmuCore/GS", "SkipDuplicateFrames", false);
  settings.SetBoolValue("Logging", "EnableSystemConsole", false);
  settings.SetBoolValue("Logging", "EnableFileLogging", true);
  // Widescreen and 60 fps patches. RichEMU writes the chosen ones to a folder of their own, so nothing else is ever loaded.
  settings.SetBoolValue("EmuCore", "EnableCheats", false);
  auto patches = rich::option("ps2_patch_folder");
  settings.SetStringValue("Folders", "Patches", patches.empty() ? "patches" : patches.c_str());
  std::vector<std::string> names;
  std::istringstream lines(rich::option("ps2_patches"));
  for(std::string name; std::getline(lines, name);) if(!name.empty()) names.push_back(name);
  settings.SetStringList("Patches", "Enable", names);
  // Twice as many pictures can need a faster console: 1 is 130%, 2 is 180% and 3 is 300%.
  settings.SetIntValue("EmuCore/Speedhacks", "EECycleRate", std::clamp(std::atoi(rich::option("ps2_cycle_rate", "0").c_str()), 0, 3));
  settings.SetBoolValue("EmuCore/GS", "LoadTextureReplacements", rich::option("hd_textures") == "1");
  settings.SetBoolValue("EmuCore/GS", "LoadTextureReplacementsAsync", true);
  // A renderer by name, for tests on machines without a graphics card.
  auto renderer = rich::option("ps2_renderer");
  if(renderer == "software") settings.SetIntValue("EmuCore/GS", "Renderer", (int)GSRendererType::SW);
  if(renderer == "vulkan") settings.SetIntValue("EmuCore/GS", "Renderer", (int)GSRendererType::VK);
#if !defined(_WIN32)
  else if(renderer.empty()) settings.SetIntValue("EmuCore/GS", "Renderer", (int)GSRendererType::VK);
#endif
  return true;
}

// Memory cards are folders, which don't fill up. All games share them, as on the console, so that a sequel finds the first part's save.
void makeCards() {
  for(int slot = 1; slot <= 2; slot++) {
    auto name = "Card" + std::to_string(slot) + ".ps2";
    std::error_code failure;
    if(!files::exists(rich::path(EmuFolders::MemoryCards) / name / "_pcsx2_superblock", failure))
      FileMcd_CreateNewCard(name, MemoryCardType::Folder, MemoryCardFileType::MaxCount);
    auto key = "Slot" + std::to_string(slot);
    settings.SetBoolValue("MemoryCards", (key + "_Enable").c_str(), true);
    settings.SetStringValue("MemoryCards", (key + "_Filename").c_str(), name.c_str());
  }
}

void finishStart(bool worked, std::string reason) {
  std::lock_guard guard(frameLock);
  isStarted = worked;
  if(!worked) status = 2, problem = reason.empty() ? "The game could not be started." : reason;
  frameChanged.notify_all();
}

void console(const std::string& game) {
  if(!VMManager::Internal::CPUThreadInitialize()) finishStart(false, "There is not enough free memory for a PlayStation 2 game.");
  else {
    makeCards();
    VMManager::ApplySettings();
    VMBootParameters boot;
    if(VMManager::IsElfFileName(game)) boot.elf_override = game, boot.source_type = CDVD_SourceType::NoDisc;
    else boot.filename = game, boot.source_type = CDVD_SourceType::Iso;
    boot.fast_boot = rich::option("ps2_full_boot") != "1";
    Error failure;
    if(VMManager::Initialize(boot, &failure) != VMBootResult::StartupSuccess) finishStart(false, failure.GetDescription());
    else {
      VMManager::SetState(VMState::Running);
      finishStart(true, {});
      for(;;) {
        auto state = VMManager::GetState();
        if(state == VMState::Resetting) VMManager::Reset();
        else if(state == VMState::Stopping || state == VMState::Shutdown) break;
        else if(state == VMState::Paused) VMManager::SetState(VMState::Running);
        else VMManager::Execute();
      }
      VMManager::Shutdown(false);
      std::lock_guard guard(frameLock);
      if(!isQuitting) status = 1;
      frameChanged.notify_all();
    }
  }
  VMManager::Internal::CPUThreadShutdown();
}

// Has the console's thread do something between two frames.
bool onConsole(std::function<void()> work) {
  std::unique_lock guard(frameLock);
  if(!isStarted || status) return false;
  task = std::move(work);
  frameChanged.notify_all();
  frameChanged.wait(guard, [] { return !task || status; });
  bool done = !task;
  task = nullptr;
  return done;
}

void readPads() {
  using Pad2 = PadDualshock2;
  static const std::pair<int, int> buttons[] = {
    {RICH_UP, Pad2::PAD_UP}, {RICH_DOWN, Pad2::PAD_DOWN}, {RICH_LEFT, Pad2::PAD_LEFT}, {RICH_RIGHT, Pad2::PAD_RIGHT},
    {RICH_CROSS, Pad2::PAD_CROSS}, {RICH_CIRCLE, Pad2::PAD_CIRCLE}, {RICH_SQUARE, Pad2::PAD_SQUARE}, {RICH_TRIANGLE, Pad2::PAD_TRIANGLE},
    {RICH_L, Pad2::PAD_L1}, {RICH_R, Pad2::PAD_R1}, {RICH_L3, Pad2::PAD_L3}, {RICH_R3, Pad2::PAD_R3}, {RICH_SELECT, Pad2::PAD_SELECT}, {RICH_START, Pad2::PAD_START}};
  auto half = [](int value) { return std::clamp(value / 32767.f, 0.f, 1.f); };
  for(u32 port = 0; port < 2; port++) {
    auto& pad = rich::pads[port];
    auto set = [&](int input, float value) { Pad::SetControllerState(port, input, value); };
    for(auto [from, to] : buttons) set(to, pad.buttons[from] ? 1.f : 0.f);
    set(Pad2::PAD_L2, pad.buttons[RICH_L2] ? 1.f : half(pad.axes[RICH_TRIGGER_L]));
    set(Pad2::PAD_R2, pad.buttons[RICH_R2] ? 1.f : half(pad.axes[RICH_TRIGGER_R]));
    set(Pad2::PAD_L_LEFT, half(-pad.x)), set(Pad2::PAD_L_RIGHT, half(pad.x));
    set(Pad2::PAD_L_UP, half(-pad.y)), set(Pad2::PAD_L_DOWN, half(pad.y));
    int x = pad.axes[RICH_RIGHT_X], y = pad.axes[RICH_RIGHT_Y];
    set(Pad2::PAD_R_LEFT, half(-x)), set(Pad2::PAD_R_RIGHT, half(x));
    set(Pad2::PAD_R_UP, half(-y)), set(Pad2::PAD_R_DOWN, half(y));
  }
}

files::path stateFile() { return rich::path(EmuFolders::Savestates) / "richemu.p2s"; }

}

void Host::ReportErrorAsync(const std::string_view title, const std::string_view message) {
  ERROR_LOG("{}: {}", title, message);
}

void Host::RequestVMShutdown(bool, bool, bool) { VMManager::SetState(VMState::Stopping); }

void Host::RunOnCPUThread(std::function<void()> function, bool block) {
  if(block) onConsole(std::move(function));
  else std::thread([function = std::move(function)]() mutable { onConsole(std::move(function)); }).detach();
}

// The console calls this at the start of each vertical blank.
void Host::PumpMessagesOnCPUThread() {
  std::unique_lock guard(frameLock);
  frameAsked = false;
  frameChanged.notify_all();
  while(!isQuitting && !frameAsked) {
    if(task) {
      auto work = task;
      guard.unlock();
      work();
      guard.lock();
      task = nullptr;
      frameChanged.notify_all();
      // A reset only happens once the console is let go.
      if(VMManager::GetState() != VMState::Running) return;
    }
    else frameChanged.wait(guard);
  }
  if(isQuitting) VMManager::SetState(VMState::Stopping);
  else readPads();
}

void Host::OnPicture(const u8* rgba, u32 pitch, u32 width, u32 height, float aspect) {
  std::lock_guard guard(pictureLock);
  isFresh = true;
  if(!rgba) {
    std::fill(fresh.begin(), fresh.end(), 0xFF000000);
    return;
  }
  fresh.resize((size_t)width * height);
  for(u32 y = 0; y < height; y++) {
    auto from = reinterpret_cast<const u32*>(rgba + (size_t)y * pitch);
    auto to = fresh.data() + (size_t)y * width;
    for(u32 x = 0; x < width; x++) to[x] = 0xFF000000 | (from[x] & 0xFF) << 16 | (from[x] & 0xFF00) | (from[x] >> 16 & 0xFF);
  }
  freshWidth = width, freshHeight = height, freshAspect = aspect;
}

void Host::OnSound(const float* stereo, u32 frames, u32 rate) {
  int16_t samples[256];
  rich::sampleRate = (int)rate;
  for(u32 done = 0; done < frames;) {
    u32 count = std::min<u32>(frames - done, 128);
    for(u32 n = 0; n < count * 2; n++) samples[n] = (int16_t)std::clamp(stereo[done * 2 + n] * 32767.f, -32768.f, 32767.f);
    rich::pushAudio(samples, count);
    done += count;
  }
}

void Host::OnVibration(u32 pad, float strong, float weak) {
  if(pad < 2) rich::pads[pad].strong = (uint16_t)(std::clamp(strong, 0.f, 1.f) * 65535), rich::pads[pad].weak = (uint16_t)(std::clamp(weak, 0.f, 1.f) * 65535);
}

extern "C" {

int rich_load(int system, const char* rom_path, const uint8_t*, size_t) {
  rich_unload();
  if(system != RICH_PS2) return rich::fail("This engine only runs PlayStation 2 games.");
  if(FILE* file = rich::open(rich::path(rom_path))) fclose(file);
  else return rich::fail("The game file could not be opened.");
  std::error_code failure;
  auto folder = rich::path(rich::option("data")) / "ps2";
  for(auto part : {"bios", "inis", "logs", "sstates", "memcards", "cache", "snaps", "textures", "patches", "cheats", "gamesettings", "inputprofiles", "resources", "videos", "covers"})
    files::create_directories(folder / part, failure);
  if(failure) return rich::fail("The folder " + text(folder) + " could not be made.");
  problem.clear();
  if(!prepare(folder)) return rich::fail(problem);
  if(!findBios(folder))
    return rich::fail("PlayStation 2 games need the console's BIOS. Copy it from your own PlayStation 2, put it in the BIOS folder (Settings opens it), and try again.");
  VMManager::Internal::LoadStartupSettings();

  frameAsked = isStarted = isQuitting = false, status = 0;
  consoleThread.SetStackSize((u32)VMManager::EMU_THREAD_STACK_SIZE);
  if(!consoleThread.Start([game = std::string(rom_path)] { console(game); })) return rich::fail("The PlayStation 2 could not be started.");
  {
    std::unique_lock guard(frameLock);
    frameChanged.wait(guard, [] { return isStarted || status; });
  }
  if(!isStarted) return rich::fail("The game could not be started: " + problem);
  rich::width = 640, rich::height = 448;
  rich::pixels.assign(640 * 448, 0xFF000000);
  return 1;
}

void rich_unload(void) {
  if(consoleThread.Joinable()) {
    {
      std::lock_guard guard(frameLock);
      isQuitting = true;
      frameChanged.notify_all();
    }
    consoleThread.Join();
  }
  isStarted = false, status = 0;
  {
    std::lock_guard guard(pictureLock);
    isFresh = false;
    fresh.clear();
    freshWidth = freshHeight = 0;
  }
  rich::clear();
}

void rich_reset(void) {
  onConsole([] { VMManager::Reset(); });
}

void rich_run_frame(void) {
  {
    std::unique_lock guard(frameLock);
    if(!isStarted || status) return;
    frameAsked = true;
    frameChanged.notify_all();
    frameChanged.wait_for(guard, 250ms, [] { return !frameAsked || status; });
  }
  std::lock_guard guard(pictureLock);
  if(!isFresh) return;
  isFresh = false;
  if(fresh.empty()) return;
  rich::pixels.swap(fresh);
  fresh.resize(rich::pixels.size());
  rich::width = freshWidth, rich::height = freshHeight, rich::aspect = freshAspect;
  rich::frames++;
}

int rich_status(void) { return status; }

double rich_frame_rate(void) {
  double rate = isStarted ? VMManager::GetFrameRate() : 0;
  return rate > 1 ? rate : 59.94;
}

size_t rich_get_state(uint8_t* data, size_t capacity) {
  // Asked for twice, first for the size. The console stands still in between, so the second time gives the same.
  static std::vector<uint8_t> kept;
  if(!data || capacity < kept.size() || kept.empty()) {
    std::string failure;
    kept.clear();
    bool done = onConsole([&] {
      std::error_code ignored;
      files::remove(stateFile(), ignored);
      VMManager::SaveState(text(stateFile()).c_str(), false, false, [&](const std::string& reason) { failure = reason; });
    });
    if(!done || !failure.empty() || !rich::read(stateFile(), kept)) {
      rich::error = failure.empty() ? "The game could not be saved here." : failure;
      return 0;
    }
  }
  size_t size = kept.size();
  if(data && capacity >= size) {
    std::copy(kept.begin(), kept.end(), data);
    kept.clear();
  }
  return size;
}

int rich_set_state(const uint8_t* data, size_t size) {
  auto file = stateFile();
  std::string failure;
  bool worked = FileSystem::WriteBinaryFile(text(file).c_str(), data, size);
  worked = worked && onConsole([&] {
    Error reason;
    if(!VMManager::LoadState(text(file).c_str(), &reason)) failure = reason.GetDescription(), failure += failure.empty() ? "The saved game could not be read." : "";
  });
  if(worked && failure.empty()) return 1;
  rich::error = failure.empty() ? "The saved game could not be read." : failure;
  return 0;
}

// Games save on the memory cards, which are folders in the data folder.
size_t rich_get_save(uint8_t*, size_t) { return 0; }

uint32_t rich_read_memory(uint32_t address, uint8_t* data, uint32_t size) {
  // 32 MB of main memory, then the 16 KB scratchpad.
  constexpr uint32_t Main = Ps2MemSize::MainRam, All = Main + Ps2MemSize::Scratch;
  if(!isStarted || status || !eeMem || address >= All) return 0;
  uint32_t count = std::min(size, All - address);
  for(uint32_t n = 0; n < count; n++) {
    uint32_t at = address + n;
    data[n] = at < Main ? eeMem->Main[at] : eeMem->Scratch[at - Main];
  }
  return count;
}

}
