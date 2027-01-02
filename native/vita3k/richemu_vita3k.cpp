// RichEMU's interface to Vita3K: installs the console's firmware and the game, and hands over pictures, sound,
// buttons and touches. It stands where Vita3K has its window.
#include "richemu_host.hpp"

#include <app/functions.h>
#include <app/session_controller.h>
#include <archive.h>
#include <audio/state.h>
#include <config/state.h>
#include <ctrl/state.h>
#include <display/state.h>
#include <emuenv/app_launch_request.h>
#include <emuenv/state.h>
#include <interface.h>
#include <io/state.h>
#include <mem/functions.h>
#include <module/load_module.h>
#include <modules/module_parent.h>
#include <packages/functions.h>
#include <renderer/frame_host.h>
#include <renderer/state.h>
#include <touch/state.h>
#include <util/log.h>

#include <SDL3/SDL_audio.h>

#include <atomic>
#include <chrono>
#include <condition_variable>
#include <fstream>
#include <memory>

namespace files = std::filesystem;
using namespace std::chrono_literals;

namespace {

std::mutex pictureLock;
std::vector<uint32_t> fresh; // the newest picture, written by the graphics thread
uint32_t freshWidth = 0, freshHeight = 0;
bool isFresh = false;

// Each of RichEMU's frames is one refresh of the Vita's screen.
std::mutex frameLock;
std::condition_variable frameChanged;
bool frameAsked = false;

class Screen : public renderer::FrameHost {
public:
  int scale = 1;
  renderer::DisplayHandle handle() const override { return {}; }
  int drawable_width() const override { return 960 * scale; }
  int drawable_height() const override { return 544 * scale; }
  std::vector<std::string> font_dirs() const override {
#if defined(_WIN32)
    const char* windows = std::getenv("WINDIR");
    return {std::string(windows ? windows : "C:\\Windows") + "\\Fonts\\"};
#else
    return {"/usr/local/share/fonts/", "/usr/share/fonts/"};
#endif
  }
  void show_picture(const uint32_t* pixels, uint32_t width, uint32_t height) override {
    std::lock_guard guard(pictureLock);
    fresh.resize((size_t)width * height);
    for(size_t n = 0; n < fresh.size(); n++) {
      uint32_t from = pixels[n];
      fresh[n] = 0xFF000000 | (from & 0xFF) << 16 | (from & 0xFF00) | (from >> 16 & 0xFF);
    }
    freshWidth = width, freshHeight = height, isFresh = true;
  }
};

constexpr int Rate = 48000, FrameSamples = Rate / 60, MostWaiting = FrameSamples * 2;

// A game plays several sounds at once, each at a rate of its own. They wait here until RichEMU takes a frame's worth,
// which is what keeps the game in step.
struct Port : AudioOutPort {
  std::unique_ptr<SDL_AudioStream, decltype(&SDL_DestroyAudioStream)> stream{nullptr, SDL_DestroyAudioStream};
  std::mutex lock;
  std::condition_variable taken;
  int waiting() const { return SDL_GetAudioStreamAvailable(stream.get()) / 4; }
};

class Sound : public AudioAdapter {
public:
  explicit Sound(AudioState& state) : AudioAdapter(state) {}
  bool init() override { return true; }
  AudioOutPortPtr open_port(int channels, int rate, int samples) override {
    SDL_AudioSpec from = {SDL_AUDIO_S16LE, channels, rate}, to = {SDL_AUDIO_S16, 2, Rate};
    auto port = std::make_shared<Port>();
    port->stream.reset(SDL_CreateAudioStream(&from, &to));
    if(!port->stream) return nullptr;
    port->len_microseconds = samples * 1000000ull / rate;
    port->len_bytes = samples * channels * 2;
    return port;
  }
  void audio_output(AudioOutPort& base, const void* samples) override {
    auto& port = static_cast<Port&>(base);
    std::unique_lock guard(port.lock);
    while(!port.stopping && port.waiting() > MostWaiting) port.taken.wait_for(guard, 50ms);
    if(!port.stopping) SDL_PutAudioStreamData(port.stream.get(), samples, port.len_bytes);
  }
  void set_volume(AudioOutPort& port, float volume) override { SDL_SetAudioStreamGain(static_cast<Port&>(port).stream.get(), volume); }
  int get_rest_sample(AudioOutPort& port) override { return static_cast<Port&>(port).waiting(); }
  void wake_all_ports() override {
    for(auto& [id, port] : state.out_ports) static_cast<Port&>(*port).taken.notify_all();
  }
};

struct Console {
  EmuEnvState env;
  Screen screen;
  app::AppSessionController session{env};
  std::string title;
  int status = 0;
};
std::unique_ptr<Console> console;
bool isLogging = false;

std::string text(const files::path& path) {
  auto utf8 = path.u8string();
  return {utf8.begin(), utf8.end()};
}

fs::path theirs(const files::path& path) { return fs_utils::utf8_to_path(text(path)); }

// What a file is, without reading all of it.
std::string stamp(const files::path& file) {
  std::error_code problem;
  auto size = files::file_size(file, problem);
  auto time = files::last_write_time(file, problem).time_since_epoch().count();
  return text(file.filename()) + "|" + std::to_string(size) + "|" + std::to_string(time);
}

std::vector<std::string> readLines(const files::path& file) {
  std::vector<std::string> lines;
  std::ifstream stream(file);
  for(std::string line; std::getline(stream, line);) lines.push_back(line);
  return lines;
}

// Sony's update files, which hold the console's own programs and fonts. Each is unpacked once.
void installFirmware(const files::path& folder) {
  std::error_code problem;
  auto record = folder / "firmware.txt";
  auto done = readLines(record);
  auto system = rich::path(rich::option("system"));
  std::vector<files::path> found;
  for(auto& place : {system, system / "vita"})
    for(auto& entry : files::directory_iterator(place, problem)) {
      auto extension = text(entry.path().extension());
      std::transform(extension.begin(), extension.end(), extension.begin(), [](unsigned char c) { return (char)std::tolower(c); });
      char mark[8] = {};
      if(extension != ".pup") continue;
      std::ifstream(entry.path(), std::ios::binary).read(mark, 8);
      if(!std::memcmp(mark, "SCEUF\0\0\1", 8)) // the PlayStation 3 has a 0 at the end
        found.push_back(entry.path());
    }
  std::sort(found.begin(), found.end());
  for(auto& file : found) {
    auto name = stamp(file);
    if(std::find(done.begin(), done.end(), name) != done.end()) continue;
    try {
      install_pup(theirs(folder / "fs"), theirs(file));
      std::ofstream(record, std::ios::app) << name << "\n";
    } catch(const std::exception& failure) {
      LOG_ERROR("The firmware {} could not be installed: {}", text(file), failure.what());
      files::remove_all(folder / "fs/PUP_DEC", problem);
    }
  }
}

// Unpacks the game on its first start, or when its file has changed. Gives its serial number, or nothing.
std::string installGame(const files::path& folder, const files::path& rom) {
  std::error_code problem;
  auto record = folder / "games" / (rich::option("game", "game") + ".txt");
  auto name = stamp(rom);
  auto lines = readLines(record);
  if(lines.size() == 2 && lines[0] == name && files::exists(folder / "fs/ux0/app" / lines[1] / "eboot.bin", problem)) return lines[1];
  auto contents = install_archive(console->env, theirs(rom), nullptr, [](const std::string&, const std::string&) { return true; });
  for(auto& content : contents) if(content.category.starts_with("gd") && content.state) {
    files::create_directories(record.parent_path(), problem);
    std::ofstream(record) << name << "\n" << content.title_id << "\n";
    app::init_apps_list(console->env);
    return content.title_id;
  }
  return {};
}

void waitForFrame() {
  std::unique_lock guard(frameLock);
  while(!console->env.display.abort && !frameAsked) frameChanged.wait_for(guard, 20ms);
  frameAsked = false;
  frameChanged.notify_all();
}

bool start(const AppLaunchRequest& request) {
  auto& session = console->session;
  auto& env = console->env;
  if(!session.begin_launch(request, false)) return false;
  if(session.initialize_renderer(console->screen) && session.initialize_runtime()) {
    env.display.wait_host_frame = waitForFrame;
    if(session.load_and_run()) return true;
  }
  return false;
}

void stop(app::AppSessionStopReason reason) {
  console->session.stop(reason);
  console->env.audio.adapter.reset();
  console->env.audio.audio_backend.clear();
}

float stick(int value) { return std::clamp(value / 32767.f, -1.f, 1.f); }

void readPad() {
  static const std::pair<int, uint32_t> shared[] = {
    {RICH_UP, SCE_CTRL_UP}, {RICH_DOWN, SCE_CTRL_DOWN}, {RICH_LEFT, SCE_CTRL_LEFT}, {RICH_RIGHT, SCE_CTRL_RIGHT},
    {RICH_CROSS, SCE_CTRL_CROSS}, {RICH_CIRCLE, SCE_CTRL_CIRCLE}, {RICH_SQUARE, SCE_CTRL_SQUARE}, {RICH_TRIANGLE, SCE_CTRL_TRIANGLE},
    {RICH_SELECT, SCE_CTRL_SELECT}, {RICH_START, SCE_CTRL_START}};
  // Newer games ask in another way, where the shoulder buttons have other numbers.
  static const std::pair<int, uint32_t> extended[] = {
    {RICH_L, SCE_CTRL_L1}, {RICH_R, SCE_CTRL_R1}, {RICH_L2, SCE_CTRL_L2}, {RICH_R2, SCE_CTRL_R2}, {RICH_L3, SCE_CTRL_L3}, {RICH_R3, SCE_CTRL_R3}};
  auto& pad = rich::pads[0];
  auto& env = console->env;
  uint32_t buttons = 0, more = 0;
  for(auto [button, bit] : shared) if(pad.buttons[button]) buttons |= bit;
  for(auto [button, bit] : extended) if(pad.buttons[button]) more |= bit;
  more |= buttons;
  if(pad.buttons[RICH_L]) buttons |= SCE_CTRL_L;
  if(pad.buttons[RICH_R]) buttons |= SCE_CTRL_R;
  {
    std::lock_guard guard(env.ctrl.mutex);
    env.ctrl.keyboard_state = {buttons, more, {stick(pad.x), stick(pad.y), stick(pad.axes[RICH_RIGHT_X]), stick(pad.axes[RICH_RIGHT_Y])}};
  }
  // A touch reaches the panel on the back while L2 is held, a button that the Vita doesn't have.
  bool inside = pad.pointerX >= 0 && pad.pointerX < 1 && pad.pointerY >= 0 && pad.pointerY < 1, pressed = pad.pointerPressed && inside;
  env.touch.mouse_x = (float)(pad.pointerX * console->screen.drawable_width());
  env.touch.mouse_y = (float)(pad.pointerY * console->screen.drawable_height());
  env.touch.renderer_focused = true;
  env.touch.mouse_button_left = pressed && !pad.buttons[RICH_L2];
  env.touch.mouse_button_right = pressed && pad.buttons[RICH_L2];
  auto& overlay = env.ctrl.overlay_mouse; // Vita3K's own message boxes and keyboard
  overlay.x = (float)(pad.pointerX * 960), overlay.y = (float)(pad.pointerY * 544), overlay.pressed = pressed;
}

void takeSound() {
  auto& state = console->env.audio;
  int mixed[FrameSamples * 2] = {};
  {
    std::lock_guard guard(state.mutex);
    for(auto& [id, base] : state.out_ports) {
      auto& port = static_cast<Port&>(*base);
      int16_t samples[FrameSamples * 2];
      int count = SDL_GetAudioStreamData(port.stream.get(), samples, sizeof samples) / 2;
      for(int n = 0; n < count; n++) mixed[n] += samples[n];
      port.taken.notify_all();
    }
  }
  int16_t out[FrameSamples * 2];
  for(int n = 0; n < FrameSamples * 2; n++) out[n] = (int16_t)std::clamp(mixed[n], -32768, 32767);
  rich::pushAudio(out, FrameSamples);
}

}

extern "C" {

int rich_load(int system, const char* rom_path, const uint8_t*, size_t) {
  rich_unload();
  if(system != RICH_VITA) return rich::fail("This engine only runs PS Vita games.");
  auto rom = rich::path(rom_path);
  char mark[4] = {};
  if(std::ifstream file{rom, std::ios::binary}) file.read(mark, 4);
  else return rich::fail("The game file could not be opened.");
  if(std::memcmp(mark, "PK\3\4", 4)) return rich::fail("This is not a PS Vita game that RichEMU can install. It has to be a .vpk or .zip file.");

  std::error_code problem;
  auto folder = rich::path(rich::option("data")) / "vita", resources = rich::path(rich::option("resources")) / "vita3k";
  for(auto part : {"patch", "cheats", "cache", "fs"}) files::create_directories(folder / part, problem);
  if(problem) return rich::fail("The folder " + text(folder) + " could not be made.");
  Root root;
  root.set_vita_fs_path(theirs(folder / "fs"));
  root.set_log_path(theirs(folder));
  root.set_config_path(theirs(folder));
  root.set_shared_path(theirs(folder));
  root.set_cache_path(theirs(folder / "cache"));
  root.set_patch_path(theirs(folder / "patch"));
  root.set_cheat_path(theirs(folder / "cheats"));
  root.set_static_assets_path(theirs(resources));
  if(!isLogging) isLogging = logging::init(root, false) == Success;
  logging::set_level(spdlog::level::info);

  try {
    installFirmware(folder);
    Config config;
    config.config_path = theirs(folder);
    config.set_vita_fs_path(theirs(folder / "fs"));
    config.initial_setup = true;
    config.validation_layer = false;
    config.show_compile_shaders = false;
    config.import_textures = rich::option("hd_textures") == "1";
    config.resolution_multiplier = (float)std::clamp(std::atoi(rich::option("vita_scale", "2").c_str()), 1, 4);
    console = std::make_unique<Console>();
    auto& env = console->env;
    console->screen.scale = (int)config.resolution_multiplier;
    if(!app::init(env, config, root)) return rich::fail("The PS Vita could not be started.");
    env.audio.make_adapter = [](AudioState& state) { return std::make_unique<Sound>(state); };
    init_libraries(env);
    app::init_apps_list(env);
    app::load_users(env);
    console->title = installGame(folder, rom);
    if(console->title.empty()) return rich::fail("There is no PS Vita game in this file, or it could not be unpacked. The drive may be full.");
    // Sony's games start with PCS; people's own programs mostly run without the firmware.
    if(console->title.starts_with("PCS") && !app::has_firmware_installed(env))
      return rich::fail("PS Vita games need the console's firmware. Get PSVUPDAT.PUP and the font package PSP2UPDAT.PUP from PlayStation's website, add them under Settings, Console BIOS files, and try again.");
    if(!start({.app_path = console->title})) return rich::fail("The game could not be started. PS Vita games need a graphics card with Vulkan, and some don't work yet.");
  } catch(const std::exception& failure) {
    return rich::fail(std::string("The game could not be started: ") + failure.what());
  }
  rich::aspect = 960.0 / 544;
  rich::width = 960, rich::height = 544;
  rich::pixels.assign(960 * 544, 0xFF000000);
  return 1;
}

void rich_unload(void) {
  if(console) {
    stop(app::AppSessionStopReason::UserRequest);
    console.reset();
  }
  isFresh = false;
  rich::clear();
}

void rich_reset(void) {
  if(!console) return;
  stop(app::AppSessionStopReason::Relaunch);
  console->status = start({.app_path = console->title}) ? 0 : 2;
}

void rich_run_frame(void) {
  if(!console || console->status) return;
  readPad();
  {
    std::unique_lock guard(frameLock);
    frameAsked = true;
    frameChanged.notify_all();
    frameChanged.wait_for(guard, 100ms, [] { return !frameAsked; });
  }
  takeSound();
  if(auto request = console->env.take_app_launch_request()) {
    bool again = request->reason != AppLaunchReason::ProcessExit;
    stop(again ? app::AppSessionStopReason::Relaunch : app::AppSessionStopReason::UserRequest);
    console->status = !again ? 1 : start(*request) ? 0 : 2;
  }
  std::lock_guard guard(pictureLock);
  if(!isFresh) return;
  rich::pixels.swap(fresh);
  rich::width = freshWidth, rich::height = freshHeight, isFresh = false;
  rich::frames++;
}

int rich_status(void) { return console ? console->status : 0; }
double rich_frame_rate(void) { return 60; }

// Vita3K can't store a running game.
size_t rich_get_state(uint8_t*, size_t) {
  rich::error = "PS Vita games can't be saved at any point. Save inside the game instead.";
  return 0;
}

int rich_set_state(const uint8_t*, size_t) {
  rich::error = "PS Vita games can't be saved at any point. Save inside the game instead.";
  return 0;
}

// Games save on the console's memory card, which is a folder in the data folder.
size_t rich_get_save(uint8_t*, size_t) { return 0; }

uint32_t rich_read_memory(uint32_t address, uint8_t* data, uint32_t size) {
  if(!console || console->status) return 0;
  auto& mem = console->env.mem;
  uint32_t count = 0;
  for(; count < size && is_valid_addr(mem, address + count); count++) data[count] = mem.memory[address + count];
  return count;
}

}
