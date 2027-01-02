#include <ares/ares.hpp>
#include <ares/resource/resource.hpp>
#include <mia/mia.hpp>
#include <nall/arguments.hpp>

// nall gives this name its own meaning, which would break the declarations below on Windows.
#undef dllexport
#include <richemu_core.h>

#include <array>
#include <cmath>
#include <cstring>
#include <deque>
#include <map>
#include <string>
#include <vector>

#if defined(__APPLE__)
  #include <dlfcn.h>
#endif

auto nesReadCartridge(uint16_t address) -> uint8_t;
namespace ares::Famicom { auto load(Node::System& node, string name) -> bool; }
namespace ares::SuperFamicom { auto load(Node::System& node, string name) -> bool; auto option(string name, string value) -> bool; }
namespace ares::MegaDrive { auto load(Node::System& node, string name) -> bool; auto option(string name, string value) -> bool; }
namespace ares::Nintendo64 { auto load(Node::System& node, string name) -> bool; auto option(string name, string value) -> bool; }

// nall's entry point refers to this; a library never runs it.
namespace nall { auto main(Arguments) -> void {} }

namespace {

constexpr int SampleRate = 48000;

const std::map<std::string, int> ButtonNames = {
  {"Up", RICH_UP}, {"Down", RICH_DOWN}, {"Left", RICH_LEFT}, {"Right", RICH_RIGHT},
  {"A", RICH_A}, {"B", RICH_B}, {"C", RICH_C}, {"X", RICH_X}, {"Y", RICH_Y}, {"Z", RICH_Z},
  {"L", RICH_L}, {"R", RICH_R}, {"Select", RICH_SELECT}, {"Start", RICH_START}, {"Mode", RICH_MODE},
  {"C-Up", RICH_C_UP}, {"C-Down", RICH_C_DOWN}, {"C-Left", RICH_C_LEFT}, {"C-Right", RICH_C_RIGHT},
};

struct Pad {
  std::array<bool, RICH_BUTTON_COUNT> buttons{};
  int x = 0, y = 0;
  double pointerX = -1, pointerY = -1;  // 0..1 across the picture; outside that is off the screen
  bool pointerPressed = false;
  uint16_t strong = 0, weak = 0;
};

struct Host : ares::Platform {
  int system = -1;
  ares::Node::System root;
  std::shared_ptr<mia::Pak> game, console, controllerPak;
  std::array<Pad, RICH_MAX_PLAYERS> pads;
  std::vector<ares::Node::Audio::Stream> streams;
  std::map<std::string, ares::Node::Debugger::Memory> memory;
  std::vector<uint32_t> pixels;
  uint32_t width = 0, height = 0;
  uint64_t frames = 0;
  double aspect = 4.0 / 3.0, refresh = 60.0;
  std::deque<int16_t> audioQueue;
  std::map<std::string, std::string> options;
  std::string error;
  bool graphicsFailed = false;
  bool lightGun = false;
  int runAhead = 0;     // how many frames early the picture is shown
  bool hidden = false;  // running a frame whose picture is not for showing

  auto attach(ares::Node::Object node) -> void override {
    if(auto stream = node->cast<ares::Node::Audio::Stream>()) {
      streams = root->find<ares::Node::Audio::Stream>();
      stream->setResamplerFrequency(SampleRate);
    }
  }

  auto detach(ares::Node::Object node) -> void override {
    if(auto stream = node->cast<ares::Node::Audio::Stream>()) std::erase(streams, stream);
  }

  auto pak(ares::Node::Object node) -> std::shared_ptr<vfs::directory> override {
    auto name = node->name();
    if(name == "Gamepad") return controllerPak ? controllerPak->pak : nullptr;
    if(name.endsWith(" Cartridge")) return game->pak;
    return console->pak;
  }

  auto status(string_view message) -> void override {
    if(string{message}.beginsWith("Vulkan init failed")) graphicsFailed = true;
    if(getenv("RICHEMU_LOG")) fprintf(stderr, "[ares] %s\n", (const char*)string{message});
  }

  auto refreshRateHint(double rate) -> void override { if(rate > 1) refresh = rate; }

  auto video(ares::Node::Video::Screen node, const u32* data, u32 pitch, u32 w, u32 h) -> void override {
    if(hidden) return;
    pixels.resize((size_t)w * h);
    for(u32 y = 0; y < h; y++) {
      auto source = data + y * (pitch >> 2);
      auto target = pixels.data() + (size_t)y * w;
      for(u32 x = 0; x < w; x++) target[x] = source[x] | 0xff000000;
    }
    width = w, height = h;
    double displayWidth = node->width() * node->scaleX() * node->aspectX() / node->aspectY();
    double displayHeight = node->height() * node->scaleY();
    if(displayWidth > 0 && displayHeight > 0) aspect = displayWidth / displayHeight;
    frames++;
  }

  auto audio(ares::Node::Audio::Stream) -> void override {
    if(streams.empty()) return;
    while(true) {
      for(auto& stream : streams) if(!stream->pending()) return;
      f64 left = 0, right = 0;
      for(auto& stream : streams) {
        f64 samples[8] = {};
        auto channels = stream->read(samples);
        left += samples[0];
        right += channels > 1 ? samples[1] : samples[0];
      }
      auto convert = [](f64 v) { return (int16_t)std::lround(std::clamp(v, -1.0, 1.0) * 32767.0); };
      // Never hold more than half a second if nobody is listening.
      if(audioQueue.size() >= SampleRate) { audioQueue.pop_front(); audioQueue.pop_front(); }
      audioQueue.push_back(convert(left));
      audioQueue.push_back(convert(right));
    }
  }

  auto input(ares::Node::Input::Input node) -> void override {
    int player = -1;
    for(auto parent = ares::Node::parent(node); parent; parent = ares::Node::parent(parent)) {
      auto name = parent->name();
      if(name.beginsWith("Controller Port ")) { player = (int)name.slice(16).natural() - 1; break; }
    }
    if(player < 0 || player >= RICH_MAX_PLAYERS) return;
    auto& pad = pads[player];
    if(auto button = node->cast<ares::Node::Input::Button>()) {
      auto found = ButtonNames.find((const char*)node->name());
      if(found != ButtonNames.end()) button->setValue(pad.buttons[found->second]);
    } else if(auto axis = node->cast<ares::Node::Input::Axis>()) {
      if(node->name() == "X-Axis") axis->setValue(pad.x);
      if(node->name() == "Y-Axis") axis->setValue(pad.y);
    } else if(auto rumble = node->cast<ares::Node::Input::Rumble>()) {
      pad.strong = rumble->strongValue(), pad.weak = rumble->weakValue();
    }
  }

  auto region() -> string {
    string list = game->pak->attribute("region");
    auto regions = nall::split_and_strip(list, ",");
    for(string prefer : {"NTSC-U", "NTSC-J", "PAL"}) {
      if(std::ranges::find(regions, prefer) != regions.end()) return prefer;
      if(prefer != "PAL" && std::ranges::find(regions, string{"NTSC"}) != regions.end()) return "NTSC";
    }
    return regions.empty() ? string{"NTSC-U"} : regions.front();
  }

  auto connect(const string& path, const string& device = {}) -> bool {
    auto port = root->find<ares::Node::Port>(path);
    if(!port) return false;
    port->allocate(device);
    port->connect();
    return true;
  }

  // A light gun takes the place of the NES's second controller, which is where its games look for it.
  auto setLightGun(bool use) -> void {
    if(use == lightGun) return;
    connect("Controller Port 2", use ? "Zapper" : "Gamepad");
    lightGun = use;
  }

  // Touching the picture picks up the gun; pressing anything on the second controller puts it down again.
  auto updateLightGun() -> void {
    auto& pointer = pads[0];
    if(pointer.pointerPressed) setLightGun(true);
    else if(std::ranges::find(pads[1].buttons, true) != pads[1].buttons.end()) setLightGun(false);
    if(!lightGun) return;

    auto gun = root->find<ares::Node::Port>("Controller Port 2")->connected();
    auto screen = root->find<ares::Node::Video::Screen>().front();
    bool onPicture = pointer.pointerX >= 0 && pointer.pointerX < 1 && pointer.pointerY >= 0 && pointer.pointerY < 1;
    // The picture shows only part of what the console draws, so count from where that part starts.
    gun->find<ares::Node::Input::Axis>("X")->setValue(onPicture ? screen->viewportX() + (int)(pointer.pointerX * screen->viewportWidth()) : -1);
    gun->find<ares::Node::Input::Axis>("Y")->setValue(onPicture ? screen->viewportY() + (int)(pointer.pointerY * screen->viewportHeight()) : -1);
    gun->find<ares::Node::Input::Button>("Trigger")->setValue(pointer.pointerPressed);
  }

  // Games take a frame or more to show what a button did. So run the frame, look at what the next ones will show if the
  // buttons stay as they are, show that, and go back. The game itself and its sound are the same as without this.
  auto runWithLessLag() -> void {
    hidden = true;
    root->run();
    hidden = false;
    auto state = root->serialize(false);  // unlike a save state, this changes nothing, but only fits this very run of the game
    ares::silent = true;
    ares::setRunAhead(true);  // skips drawing
    for(int frame = 1; frame < runAhead; frame++) root->run();
    ares::setRunAhead(false);
    root->run();
    ares::silent = false;
    state.setReading();
    root->unserialize(state);
  }

  // Save states don't say which controller was connected, so they are always made and loaded with the gamepad.
  template<typename F> auto withoutLightGun(F&& action) {
    bool used = lightGun;
    setLightGun(false);
    auto result = action();
    setLightGun(used);
    return result;
  }

  auto option(const std::string& name, const std::string& fallback) -> std::string {
    auto found = options.find(name);
    return found == options.end() ? fallback : found->second;
  }
} host;

// Files inside the game that hold progress, as opposed to the game itself.
auto isSaveFile(const string& name) -> bool {
  return !name.endsWith(".rom") && !name.endsWith(".bml");
}

auto put32(std::vector<uint8_t>& out, uint32_t value) -> void {
  for(int shift = 0; shift < 32; shift += 8) out.push_back(value >> shift);
}

// Save layout: "RSAV", then for each file: name length, name, data length, data.
auto collectSave() -> std::vector<uint8_t> {
  std::vector<uint8_t> out;
  auto add = [&](std::shared_ptr<mia::Pak> source) {
    if(!source) return;
    for(auto& file : source->pak->files()) {
      if(!isSaveFile(file->name()) || !file->size()) continue;
      if(out.empty()) out.insert(out.end(), {'R', 'S', 'A', 'V'});
      string name = file->name();
      put32(out, name.size());
      out.insert(out.end(), name.data<u8>(), name.data<u8>() + name.size());
      put32(out, file->size());
      out.insert(out.end(), file->data(), file->data() + file->size());
    }
  };
  add(host.game);
  add(host.controllerPak);
  return out;
}

auto restoreSave(const uint8_t* data, size_t size) -> bool {
  if(!size) return true;
  if(size < 4 || memcmp(data, "RSAV", 4)) return false;
  size_t at = 4;
  auto get32 = [&](uint32_t& value) {
    if(size - at < 4) return false;
    value = data[at] | data[at + 1] << 8 | data[at + 2] << 16 | (uint32_t)data[at + 3] << 24;
    at += 4;
    return true;
  };
  while(at < size) {
    uint32_t nameSize, dataSize;
    if(!get32(nameSize) || nameSize > size - at) return false;
    std::string name((const char*)data + at, nameSize);
    at += nameSize;
    if(!get32(dataSize) || dataSize > size - at) return false;
    for(auto& source : {host.game, host.controllerPak}) {
      if(!source) continue;
      if(auto file = source->pak->write(name.c_str())) {
        if(file->size() < dataSize) file->resize(dataSize);
        memcpy(file->data(), data + at, dataSize);
        file->setAttribute("loaded", true);
        break;
      }
    }
    at += dataSize;
  }
  return true;
}

// macOS has no Vulkan of its own; use the copy that sits beside this library.
auto findVulkan() -> void {
#if defined(__APPLE__)
  Dl_info info;
  if(!dladdr((void*)&rich_load, &info)) return;
  std::string path = info.dli_fname;
  path = path.substr(0, path.rfind('/') + 1) + "libMoltenVK.dylib";
  setenv("GRANITE_VULKAN_LIBRARY", path.c_str(), 0);
#endif
}

auto fail(const std::string& message) -> int {
  rich_unload();
  host.error = message;
  return 0;
}

auto explain(const LoadResult& result) -> std::string {
  switch(result.result) {
  case romNotFound: return "The game file could not be opened.";
  case invalidROM:
  case couldNotParseManifest: return "This file is not a valid game for this system, or it is damaged.";
  case databaseNotFound: return "RichEMU's engine data files are missing.";
  case noFirmware: return "This game needs system firmware, which RichEMU does not support.";
  default: return "The game could not be loaded.";
  }
}

auto readRegion(const char* name, uint32_t offset, uint32_t invert, uint8_t& value) -> bool {
  auto found = host.memory.find(name);
  if(found == host.memory.end() || offset >= found->second->size()) return false;
  value = found->second->read(offset ^ invert);
  return true;
}

// Addresses follow rcheevos' console memory maps.
auto readByte(uint32_t address, uint8_t& value) -> bool {
  switch(host.system) {
  case RICH_NES:
    if(address < 0x2000) return readRegion("CPU RAM", address & 0x7ff, 0, value);
    if(address < 0x6000 || address >= 0x8000) return false;
    value = nesReadCartridge(address);
    return true;
  case RICH_SNES:
    if(address < 0x20000) return readRegion("CPU WRAM", address, 0, value);
    return readRegion("Cartridge RAM", address - 0x20000, 0, value);
  case RICH_GENESIS:  // sets expect 16-bit words in PC byte order
    if(address < 0x10000) return readRegion("CPU RAM", address, 1, value);
    return readRegion("Cartridge RAM", address - 0x10000, 1, value);
  case RICH_N64:      // sets expect 32-bit words in PC byte order
    return readRegion("RDRAM", address, 3, value);
  }
  return false;
}

}

extern "C" {

int rich_api_version(void) { return RICH_API_VERSION; }
const char* rich_last_error(void) { return host.error.c_str(); }
void rich_set_option(const char* name, const char* value) {
  if(!strcmp(name, "run_ahead")) host.runAhead = std::clamp(atoi(value), 0, RICH_MAX_RUN_AHEAD);
  else host.options[name] = value;
}

int rich_load(int system, const char* rom_path, const uint8_t* save, size_t save_size) {
  rich_unload();
  host.error.clear();
  ares::platform = &host;
  mia::setResourceLocation([] { return string{host.option("resources", "").c_str()}; });
  mia::setSaveLocation([] { return string{}; });

  static const char* names[] = {"Famicom", "Super Famicom", "Mega Drive", "Nintendo 64"};
  if(system < RICH_NES || system > RICH_N64) return fail("This engine does not run that system.");
  host.system = system;

  host.game = mia::Medium::create(names[system]);
  if(!file::exists(rom_path)) return fail("The game file could not be opened.");
  if(auto result = host.game->load(rom_path); result != successful) return fail(explain(result));
  host.console = mia::System::create(names[system]);
  if(auto result = host.console->load(); result != successful) return fail(explain(result));

  bool usesControllerPak = system == RICH_N64 && host.game->pak->attribute("port1/cpak").boolean();
  if(usesControllerPak) {
    host.controllerPak = mia::Pak::create("Nintendo 64");
    host.controllerPak->pak->append("save.pak", 32_KiB);
  }
  if(!restoreSave(save, save_size)) return fail("The save file for this game is damaged.");

  auto region = host.region();
  bool loaded = false;
  if(system == RICH_NES) {
    loaded = ares::Famicom::load(host.root, {"[Nintendo] Famicom (", region, ")"});
  } else if(system == RICH_SNES) {
    // Must be set before loading: it selects which picture chip implementation exists.
    ares::SuperFamicom::option("Pixel Accuracy", host.option("snes_accurate", "true").c_str());
    loaded = ares::SuperFamicom::load(host.root, {"[Nintendo] Super Famicom (", region, ")"});
  } else if(system == RICH_GENESIS) {
    ares::MegaDrive::option("TMSS", "false");
    loaded = ares::MegaDrive::load(host.root, {"[Sega] Mega Drive (", region, ")"});
  } else {
    findVulkan();
    host.graphicsFailed = false;
    ares::Nintendo64::option("Quality", host.option("n64_quality", "SD").c_str());
    ares::Nintendo64::option("Enable GPU acceleration", "true");
    ares::Nintendo64::option("Recompiler", host.option("n64_recompiler", "true").c_str());
    ares::Nintendo64::option("Expansion Pak", "true");
    ares::Nintendo64::option("Boot Check", host.option("n64_boot_check", "true").c_str());
    loaded = ares::Nintendo64::load(host.root, {"[Nintendo] Nintendo 64 (", region, ")"});
  }
  if(!loaded) return fail("The console could not be started for this game.");

  if(!host.connect("Cartridge Slot")) return fail("The game could not be inserted.");
  for(int player = 1; player <= (system == RICH_N64 ? 4 : 2); player++) {
    string path{"Controller Port ", player};
    auto device = system == RICH_GENESIS && host.option("genesis_pad", "6") == "6" ? "Fighting Pad"
                : system == RICH_GENESIS ? "Control Pad" : "Gamepad";
    // Jeopardy! ignores all input when a fourth controller is plugged in.
    if(player == 4 && host.game->pak->attribute("id") == "NJOE") break;
    host.connect(path, device);
    if(system != RICH_N64) continue;
    if(player == 1 && usesControllerPak) host.connect({path, "/Gamepad/Pak"}, "Controller Pak");
    else if(host.game->pak->attribute({"port", player, "/rpak"}).boolean()) host.connect({path, "/Gamepad/Pak"}, "Rumble Pak");
  }

  for(auto& node : host.root->find<ares::Node::Debugger::Memory>()) host.memory[(const char*)node->name()] = node;
  // Leave out the border around the game's picture, which a TV's edges would have hidden.
  for(auto& screen : host.root->find<ares::Node::Video::Screen>()) screen->setOverscan(false);
  host.root->power();
  if(system == RICH_N64) {
    // ares starts its N64 renderer on the first frame, so that is when we learn whether it works.
    host.root->run();
    if(host.graphicsFailed) return fail("N64 games need a graphics card with Vulkan support. Updating your graphics driver may help.");
  }
  return 1;
}

void rich_unload(void) {
  if(host.root) {
    host.root->unload();
    host.root.reset();
  }
  host.streams.clear();
  host.memory.clear();
  host.game.reset();
  host.console.reset();
  host.controllerPak.reset();
  host.pads = {};
  host.lightGun = false;
  host.audioQueue.clear();
  host.pixels.clear();
  host.width = host.height = 0;
  host.frames = 0;
  host.refresh = 60.0;
  host.system = -1;
}

void rich_reset(void) { if(host.root) host.root->power(true); }
void rich_run_frame(void) {
  if(!host.root) return;
  if(host.system == RICH_NES) host.updateLightGun();
  // The N64 takes too much work to run twice, and a light gun has to see the picture that is on the screen.
  if(host.runAhead && host.system != RICH_N64 && !host.lightGun && co_serializable()) host.runWithLessLag();
  else host.root->run();
}

int rich_status(void) { return host.root ? 0 : 2; }

double rich_frame_rate(void) { return host.refresh; }
int rich_sample_rate(void) { return SampleRate; }

void rich_get_video(rich_video* out) {
  *out = {host.pixels.data(), host.width, host.height, host.width * 4, host.aspect, host.frames};
}

int rich_read_audio(int16_t* samples, int max_frames) {
  int count = std::min<int>(max_frames, host.audioQueue.size() / 2);
  std::copy_n(host.audioQueue.begin(), count * 2, samples);
  host.audioQueue.erase(host.audioQueue.begin(), host.audioQueue.begin() + count * 2);
  return count;
}

void rich_set_button(int player, int button, int pressed) {
  if(player < 0 || player >= RICH_MAX_PLAYERS || button < 0 || button >= RICH_BUTTON_COUNT) return;
  host.pads[player].buttons[button] = pressed;
}

void rich_set_stick(int player, int x, int y) {
  if(player < 0 || player >= RICH_MAX_PLAYERS) return;
  host.pads[player].x = x, host.pads[player].y = y;
}

void rich_set_axis(int, int, int) {}

void rich_set_pointer(int player, double x, double y, int pressed) {
  if(player < 0 || player >= RICH_MAX_PLAYERS) return;
  host.pads[player].pointerX = x, host.pads[player].pointerY = y, host.pads[player].pointerPressed = pressed;
}

void rich_get_rumble(int player, uint16_t* strong, uint16_t* weak) {
  *strong = *weak = 0;
  if(player < 0 || player >= RICH_MAX_PLAYERS) return;
  *strong = host.pads[player].strong, *weak = host.pads[player].weak;
}

size_t rich_get_state(uint8_t* data, size_t capacity) {
  if(!host.root) return 0;
  auto state = host.withoutLightGun([] { return host.root->serialize(); });
  if(data && capacity >= state.size()) memcpy(data, state.data(), state.size());
  return state.size();
}

int rich_set_state(const uint8_t* data, size_t size) {
  if(!host.root || !size) return 0;
  serializer state{data, (u32)size};
  if(host.withoutLightGun([&] { return host.root->unserialize(state); })) return 1;
  host.error = "This save state does not match this game or this version of RichEMU.";
  return 0;
}

size_t rich_get_save(uint8_t* data, size_t capacity) {
  if(!host.root) return 0;
  host.root->save();
  auto save = collectSave();
  if(data && capacity >= save.size()) memcpy(data, save.data(), save.size());
  return save.size();
}

uint32_t rich_read_memory(uint32_t address, uint8_t* data, uint32_t size) {
  uint32_t count = 0;
  while(count < size && readByte(address + count, data[count])) count++;
  return count;
}

}
