// RichEMU's interface to RPCS3: installs the console's firmware and the game, starts it, and hands over pictures, sound
// and buttons. It stands where RPCS3 has its windows.
#include "stdafx.h"
#include "engine.hpp"

#if defined(_WIN32)
#include <winsock2.h> // before the headers below, which bring in windows.h and with it the older winsock.h
#include <windows.h>
#endif

#include "Crypto/unpkg.h"
#include "Crypto/unself.h"
#include "Emu/Audio/AudioBackend.h"
#include "Emu/Audio/audio_device_enumerator.h"
#include "Emu/Cell/Modules/cellAudio.h"
#include "Emu/Cell/Modules/cellMusic.h"
#include "Emu/Cell/Modules/cellOskDialog.h"
#include "Emu/Cell/lv2/sys_rsxaudio.h"
#include "Emu/IdManager.h"
#include "Emu/Io/Null/NullKeyboardHandler.h"
#include "Emu/Io/Null/NullMouseHandler.h"
#include "Emu/Io/Null/null_camera_handler.h"
#include "Emu/Io/Null/null_music_handler.h"
#include "Emu/Memory/vm.h"
#include "Emu/RSX/Core/RSXRendererFactory.h"
#include "Emu/RSX/GSFrameBase.h"
#include "Emu/RSX/VK/vkutils/instance.h"
#include "Emu/System.h"
#include "Emu/VFS.h"
#include "Emu/emu_callbacks.h"
#include "Emu/system_config.h"
#include "Emu/system_utils.hpp"
#include "Emu/vfs_config.h"
#include "Input/pad_thread.h"
#include "Loader/PUP.h"
#include "Loader/TAR.h"
#include "Utilities/Thread.h"
#include "util/logs.hpp"
#include "util/sysinfo.hpp"
#include "util/video_source.h"

#include <stb_image.h>

#include "richemu_host.hpp"

#include <chrono>
#include <condition_variable>
#include <fstream>
#include <functional>

#if defined(_WIN32)
#include <process.h>
#else
#include <pthread.h>
#include <sys/prctl.h>
#include <sys/resource.h>
#endif

LOG_CHANNEL(rich_log, "RichEMU");

extern std::string g_host_data_dir;
extern const std::map<std::string_view, int> g_prx_list;

namespace rsx::overlays {
extern void reset_performance_overlay();
extern void reset_debug_overlay();
}

namespace files = std::filesystem;
using Clock = std::chrono::steady_clock;

namespace {

std::mutex pictureLock;
std::vector<uint32_t> fresh; // the newest picture, written by the graphics thread
uint32_t freshWidth = 0, freshHeight = 0;
bool isFresh = false;
int scale = 1;

std::mutex controllerLock;
richemu::Controller controllers[RICH_MAX_PLAYERS];

// RPCS3 wants one thread for starting, pausing and stopping, which in its own program is that of the windows.
std::mutex workLock;
std::condition_variable workChanged;
std::deque<std::pair<std::function<void()>, atomic_t<u32>*>> work;
bool isPrepared = false;
thread_local bool isConsoleThread = false;

std::atomic<int> status = 0;
std::atomic<bool> isPlaying = false, isPausedByUs = false;
std::atomic<Clock::rep> lastAsked = 0;
std::string problem; // why RPCS3 gave up
files::path dataFolder;

std::string text(const files::path& path) {
  auto utf8 = path.u8string();
  return {utf8.begin(), utf8.end()};
}

class Screen : public GSFrameBase {
public:
  void close() override {}
  void reset() override {}
  video_renderer renderer() const override { return g_cfg.video.renderer; }
  bool shown() override { return true; }
  void hide() override {}
  void show() override {}
  void toggle_fullscreen() override {}
  void delete_context(draw_context_t) override {}
  draw_context_t make_context() override { return nullptr; }
  void set_current(draw_context_t) override {}
  void flip(draw_context_t, bool) override {}
  int client_width() override { return 1280 * scale; }
  int client_height() override { return 720 * scale; }
  f64 client_display_rate() override { return 60; }
  bool has_alpha() override { return false; }
  display_handle_t handle() const override { return {}; }
  bool can_consume_frame() const override { return false; }
  void present_frame(std::vector<u8>&&, u32, u32, u32, bool) const override {}
  void take_screenshot(std::vector<u8>&&, u32, u32, bool) override {}
  void update_title(double) override {}
};

void onPicture(const u32* pixels, u32 width, u32 height) {
  std::lock_guard guard(pictureLock);
  fresh.resize((size_t)width * height);
  for(size_t n = 0; n < fresh.size(); n++) fresh[n] = pixels[n] | 0xFF000000;
  freshWidth = width, freshHeight = height, isFresh = true;
}

// RichEMU takes a frame's worth of sound at a time, which RPCS3 mixes at that moment.
class Sound final : public AudioBackend {
public:
  static inline std::mutex currentLock;
  static inline Sound* current = nullptr;

  Sound() {
    std::lock_guard guard(currentLock);
    current = this;
  }
  ~Sound() override {
    std::lock_guard guard(currentLock);
    if(current == this) current = nullptr;
  }
  std::string_view GetName() const override { return "RichEMU"sv; }
  bool Open(std::string_view, AudioFreq rate, AudioSampleSize size, AudioChannelCnt channels, audio_channel_layout layout) override {
    std::lock_guard guard(m_cb_mutex);
    m_sampling_rate = rate, m_sample_size = size;
    setup_channel_layout(static_cast<u32>(channels), 2, layout, rich_log);
    rich::sampleRate = static_cast<int>(rate);
    return true;
  }
  void Close() override { Pause(); }
  f64 GetCallbackFrameLen() override { return 1. / 60; }
  void Play() override { m_playing = true; }
  void Pause() override {
    std::lock_guard guard(m_cb_mutex);
    m_playing = false;
  }
  void take(double seconds) {
    std::unique_lock guard(m_cb_mutex, std::defer_lock);
    if(!guard.try_lock_for(std::chrono::milliseconds(2)) || !m_playing || !m_write_callback) return;
    owed += seconds * get_sampling_rate();
    const u32 count = (u32)owed, channels = get_channels(), size = count * channels * get_sample_size();
    owed -= count;
    raw.resize(size / 4 + 1);
    const u32 got = std::min(m_write_callback(size, raw.data()), size) / (channels * get_sample_size());
    out.resize(got * 2);
    for(u32 n = 0; n < got; n++) for(u32 side = 0; side < 2; side++) {
      const u32 at = n * channels + std::min(side, channels - 1);
      out[n * 2 + side] = get_convert_to_s16() ? reinterpret_cast<const s16*>(raw.data())[at] : (int16_t)std::clamp(raw[at] * 32767.f, -32768.f, 32767.f);
    }
    rich::pushAudio(out.data(), got);
  }

private:
  double owed = 0;
  std::vector<float> raw;
  std::vector<int16_t> out;
};

struct NoSoundDevices : audio_device_enumerator {
  std::vector<audio_device> get_output_devices() override { return {{std::string(DEFAULT_DEV_ID), "RichEMU", 2}}; }
};

void runWork(std::unique_lock<std::mutex>& guard) {
  while(!work.empty()) {
    auto [function, done] = std::move(work.front());
    work.pop_front();
    guard.unlock();
    function();
    if(done) *done = true, done->notify_one();
    guard.lock();
  }
}

// Stops the console while RichEMU asks for no frames, as when its menu is open, and notices when a game ends.
void watch() {
  static int still = 0;
  if(!isPlaying || status) return;
  const auto state = Emu.GetStatus(false);
  if(state == system_state::frozen) status = 2;
  still = state == system_state::stopped ? still + 1 : 0;
  if(still > 20) status = 1;
  const auto quiet = Clock::now() - Clock::time_point(Clock::duration(lastAsked.load()));
  if(!isPausedByUs && state == system_state::running && quiet > std::chrono::milliseconds(400)) {
    isPausedByUs = true;
    Emu.Pause(false, false);
  } else if(isPausedByUs && quiet < std::chrono::milliseconds(200)) {
    isPausedByUs = false;
    Emu.Resume();
  }
}

[[noreturn]] void consoleThread() {
  isConsoleThread = true;
  std::unique_lock guard(workLock);
  for(;;) {
    workChanged.wait_for(guard, std::chrono::milliseconds(25), [] { return !work.empty(); });
    runWork(guard);
    guard.unlock();
    watch();
    guard.lock();
  }
}

void startConsoleThread() {
  // RPCS3 expects this much room on the stack.
#if defined(_WIN32)
  auto thread = _beginthreadex(nullptr, 0x800000, [](void*) -> unsigned { consoleThread(); }, nullptr, STACK_SIZE_PARAM_IS_A_RESERVATION, nullptr);
  CloseHandle(reinterpret_cast<HANDLE>(thread));
#else
  pthread_attr_t size;
  pthread_attr_init(&size);
  pthread_attr_setstacksize(&size, 0x800000);
  pthread_t thread;
  pthread_create(&thread, &size, [](void*) -> void* { consoleThread(); }, nullptr);
  pthread_detach(thread);
#endif
}

void queue(std::function<void()> function, atomic_t<u32>* done = nullptr) {
  std::lock_guard guard(workLock);
  work.emplace_back(std::move(function), done);
  workChanged.notify_all();
}

// Has the console's thread do something, and waits for it unless RPCS3 gives up meanwhile.
bool onConsole(std::function<void()> function) {
  struct Turn { std::mutex lock; std::condition_variable changed; bool done = false; };
  auto turn = std::make_shared<Turn>();
  queue([turn, function = std::move(function)] {
    function();
    std::lock_guard guard(turn->lock);
    turn->done = true;
    turn->changed.notify_all();
  });
  std::unique_lock guard(turn->lock);
  while(!turn->done && status != 2) turn->changed.wait_for(guard, std::chrono::milliseconds(50));
  return turn->done;
}

void setCallbacks() {
  auto& call = g_emu_callbacks;
  call.call_from_main_thread = [](std::function<void()> function, atomic_t<u32>* done) {
    // The console's own thread would wait for itself.
    if(!done || !isConsoleThread) return queue(std::move(function), done);
    function();
    *done = true;
  };
  call.on_run = [](bool) {};
  call.on_pause = call.on_resume = call.on_stop = call.on_ready = [] {};
  call.on_missing_fw = [] { problem = "firmware"; };
  call.on_emulation_stop_no_response = [](std::shared_ptr<atomic_t<bool>> stopped, int seconds) {
    if(seconds > 20 && !(stopped && *stopped)) status = 2;
  };
  call.on_save_state_progress = [](auto&&...) {};
  call.enable_disc_eject = call.enable_disc_insert = [](bool) {};
  call.try_to_quit = [](bool, std::function<void()> finish) {
    if(finish) finish();
    return true;
  };
  call.handle_taskbar_progress = [](s32, s32) {};
  call.init_kb_handler = [] { ensure(g_fxo->init<KeyboardHandlerBase, NullKeyboardHandler>(Emu.DeserialManager())); };
  call.init_mouse_handler = [] { ensure(g_fxo->init<MouseHandlerBase, NullMouseHandler>(Emu.DeserialManager())); };
  call.init_pad_handler = [](std::string_view title) {
    ensure(g_fxo->init<named_thread<pad_thread>>(nullptr, nullptr, title));
    while(!pad::g_started) std::this_thread::sleep_for(std::chrono::milliseconds(1));
  };
  call.update_emu_settings = [] {
    audio::configure_audio();
    audio::configure_rsxaudio();
    rsx::overlays::reset_performance_overlay();
    rsx::overlays::reset_debug_overlay();
  };
  call.save_emu_settings = [] {};
  call.close_gs_frame = [] {};
  call.get_gs_frame = call.replace_gs_frame = []() -> std::unique_ptr<GSFrameBase> { return std::make_unique<Screen>(); };
  call.get_camera_handler = []() -> std::shared_ptr<camera_handler_base> { return std::make_shared<null_camera_handler>(); };
  call.get_music_handler = []() -> std::shared_ptr<music_handler_base> { return std::make_shared<null_music_handler>(); };
  call.init_gs_render = [](utils::serial* state) { rsx::create_render_thread(state); };
  call.get_audio = []() -> std::shared_ptr<AudioBackend> { return std::make_shared<Sound>(); };
  call.get_audio_enumerator = [](u64) -> std::shared_ptr<audio_device_enumerator> { return std::make_shared<NoSoundDevices>(); };
  call.get_osk_dialog = []() -> std::shared_ptr<OskDialogBase> { return nullptr; };
  call.get_localized_string = [](localized_string_id id, const char* argument) { return richemu::text(id, argument); };
  call.get_localized_u32string = [](localized_string_id id, const char* argument) { return richemu::text32(id, argument); };
  call.get_localized_setting = [](const cfg::_base*, u32) { return std::string(); };
  call.get_photo_path = [](std::string_view title) { return vfs::get("/dev_hdd0/photo/") + vfs::escape(title, true); };
  call.play_sound = [](const std::string&, std::optional<f32>) {};
  call.get_image_info = [](const std::string& file, std::string& kind, s32& width, s32& height, s32& orientation) {
    int channels = 0;
    kind.clear(), orientation = 1; // the right way up
    return stbi_info(file.c_str(), &width, &height, &channels) != 0;
  };
  call.get_scaled_image = [](const std::string& file, s32 wide, s32 high, s32& width, s32& height, u8* out, bool fit) {
    int channels = 0;
    u8* from = wide > 0 && high > 0 && out ? stbi_load(file.c_str(), &width, &height, &channels, 4) : nullptr;
    if(!from) return false;
    const int fromWidth = width, fromHeight = height;
    if(fit || width > wide || height > high) {
      const double by = std::min((double)wide / width, (double)high / height);
      width = std::max(1, (int)(width * by)), height = std::max(1, (int)(height * by));
    }
    for(int y = 0; y < height; y++) for(int x = 0; x < width; x++)
      std::memcpy(out + ((size_t)y * width + x) * 4, from + ((size_t)(y * (s64)fromHeight / height) * fromWidth + x * (s64)fromWidth / width) * 4, 4);
    stbi_image_free(from);
    return true;
  };
  call.resolve_path = [](std::string_view path) {
    std::error_code failure;
    auto full = files::canonical(rich::path(std::string(path)), failure);
    auto out = failure ? std::string() : text(full);
    std::replace(out.begin(), out.end(), '\\', '/');
    return out;
  };
  call.resolve_path_may_not_exist = [](std::string_view path) {
    std::error_code failure;
    auto out = text(files::weakly_canonical(rich::path(std::string(path)), failure));
    if(failure) out = path;
    std::replace(out.begin(), out.end(), '\\', '/');
    return out;
  };
  call.get_font_dirs = []() -> std::vector<std::string> {
#if defined(_WIN32)
    const char* windows = std::getenv("WINDIR");
    return {std::string(windows ? windows : "C:/Windows") + "/Fonts/"};
#else
    return {"/usr/local/share/fonts/", "/usr/share/fonts/"};
#endif
  };
  call.on_install_pkgs = [](const std::vector<std::string>& packages, bool disc) {
    for(auto& package : packages) if(!rpcs3::utils::install_pkg(package, disc)) return false;
    return true;
  };
  call.add_breakpoint = [](u32) {};
  call.display_sleep_control_supported = [] { return false; };
  call.enable_display_sleep = [](bool) {};
  call.check_microphone_permissions = [] {};
  call.make_video_source = []() -> std::unique_ptr<video_source> { return nullptr; };
  call.enable_gamemode = [](bool) {};
  call.get_database_config = [](const std::string&) { return std::string(); };
}

// Once for the life of the program.
bool prepare() {
  if(isPrepared) return true;
#if defined(_WIN32)
  SetProcessWorkingSetSize(GetCurrentProcess(), 0x80000000, 0xC0000000);
  WSADATA network{};
  WSAStartup(MAKEWORD(2, 2), &network);
#else
  prctl(PR_SET_TIMERSLACK, 1, 0, 0, 0);
  rlimit limit{0x80000000, 0x80000000};
  setrlimit(RLIMIT_MEMLOCK, &limit);
#endif
  g_host_data_dir = text(dataFolder);
  std::replace(g_host_data_dir.begin(), g_host_data_dir.end(), '\\', '/');
  g_host_data_dir += '/';
  static_cast<void>(named_thread("", [](int) {})); // sets up RPCS3's store of threads
  static auto log = logs::make_file_listener(g_host_data_dir + "RPCS3.log", 64 << 20);
  setCallbacks();

  std::string adapter;
  {
    vk::instance graphics;
    if(graphics.create("RichEMU", true)) {
      graphics.bind();
      auto& found = graphics.enumerate_devices();
      if(!found.empty()) adapter = found.front().get_name();
    }
  }
  if(adapter.empty()) {
    problem = "PlayStation 3 games need a graphics card with Vulkan. Update its driver and try again.";
    return false;
  }
  vk::g_host_picture = onPicture;
  Emu.SetSupportedRenderers({video_renderer::null, video_renderer::vulkan});
  Emu.SetDefaultRenderer(video_renderer::vulkan);
  Emu.SetDefaultGraphicsAdapter(adapter);
  Emu.SetHasGui(false);
  Emu.SetUsr("00000001");
  startConsoleThread();
  isPrepared = true;
  return true;
}

// What a file is, without reading all of it.
std::string stamp(const files::path& file) {
  std::error_code failure;
  auto size = files::file_size(file, failure);
  auto time = files::last_write_time(file, failure).time_since_epoch().count();
  return text(file.filename()) + "|" + std::to_string(size) + "|" + std::to_string(time);
}

std::vector<std::string> readLines(const files::path& file) {
  std::vector<std::string> lines;
  std::ifstream stream(file);
  for(std::string line; std::getline(stream, line);) lines.push_back(line);
  return lines;
}

std::string extension(const files::path& file) {
  auto out = text(file.extension());
  std::transform(out.begin(), out.end(), out.begin(), [](unsigned char c) { return (char)std::tolower(c); });
  return out;
}

std::vector<files::path> findFiles(const std::vector<files::path>& places, std::string_view ending) {
  std::vector<files::path> found;
  std::error_code failure;
  for(auto& place : places) for(auto& entry : files::directory_iterator(place, failure)) if(extension(entry.path()) == ending) found.push_back(entry.path());
  std::sort(found.begin(), found.end());
  return found;
}

// Unpacks Sony's update file, which holds the console's own programs and fonts.
bool unpackFirmware(const files::path& file) {
  pup_object update{fs::file(text(file))};
  if(static_cast<pup_error>(update) != pup_error::ok) {
    rich_log.error("%s: %s", text(file), update.get_formatted_error());
    return false;
  }
  fs::file parts = update.get_file(0x300);
  if(!parts) return false;
  tar_object packages(parts);
  vfs::mount("/dev_flash", g_cfg_vfs.get_dev_flash());
  int count = 0;
  for(auto& name : packages.get_filenames()) {
    if(name.find("dev_flash_") == umax) continue;
    auto stream = packages.get_file(name);
    if(!stream) return false;
    if(stream->m_file_handler) stream->m_file_handler->handle_file_op(*stream, 0, stream->get_size(umax), nullptr);
    fs::file package = fs::make_stream(std::move(stream->data));
    SCEDecrypter decrypter(package);
    decrypter.LoadHeaders();
    decrypter.LoadMetadata(SCEPKG_ERK, SCEPKG_RIV);
    decrypter.DecryptData();
    auto contents = decrypter.MakeFile();
    if(contents.size() < 3) return false;
    tar_object archive(contents[2]);
    if(!archive.extract()) return false;
    count++;
  }
  return count > 0;
}

// The newest-looking PS3UPDAT.PUP in the BIOS folder is installed once. The PS Vita's update files have the same ending.
void installFirmware() {
  auto system = rich::path(rich::option("system"));
  auto record = dataFolder / "firmware.txt";
  auto done = readLines(record);
  for(auto& file : findFiles({system / "ps3", system}, ".pup")) {
    char mark[8] = {};
    std::ifstream(file, std::ios::binary).read(mark, 8);
    if(std::memcmp(mark, "SCEUF\0\0\0", 8)) continue;
    auto name = stamp(file);
    if(std::find(done.begin(), done.end(), name) != done.end() && !utils::get_firmware_version().empty()) return;
    if(unpackFirmware(file)) std::ofstream(record) << name << "\n";
    return;
  }
}

// Licences for games from Sony's shop lie beside the game or in the BIOS folder.
void copyLicences(const files::path& game) {
  std::error_code failure;
  auto folder = rich::path(rpcs3::utils::get_hdd0_dir()) / "home/00000001/exdata";
  files::create_directories(folder, failure);
  auto system = rich::path(rich::option("system"));
  for(auto& file : findFiles({game.parent_path(), system, system / "ps3"}, ".rap"))
    files::copy_file(file, folder / file.filename(), files::copy_options::update_existing, failure);
}

// Unpacks a .pkg on its first start, or when the file has changed. Gives the program to start.
std::string installPackage(const files::path& file) {
  auto record = dataFolder / "games" / (rich::option("game", "game") + ".txt");
  auto name = stamp(file);
  auto lines = readLines(record);
  if(lines.size() == 2 && lines[0] == name && fs::is_file(lines[1])) return lines[1];
  std::deque<package_reader> reader;
  reader.emplace_back(text(file));
  if(!reader.front().is_valid()) {
    problem = "This .pkg file is damaged, or it is not for the PlayStation 3.";
    return {};
  }
  std::deque<std::string> programs;
  // Its workers only run on one of RPCS3's own threads.
  named_thread worker("PKG Installer", [&] { return package_reader::extract_data(reader, programs, false).error == package_install_result::error_type::no_error; });
  if(!worker()) {
    problem = "The game could not be unpacked. The drive may be full.";
    return {};
  }
  if(programs.empty() || !fs::is_file(programs.front())) {
    problem = "This file is an update or an extra for a game, not a game. It has been installed, so start the game itself now.";
    return {};
  }
  std::error_code failure;
  files::create_directories(record.parent_path(), failure);
  std::ofstream(record) << name << "\n" << programs.front() << "\n";
  return programs.front();
}

// What to hand RPCS3: for a game in a folder, the folder that stands for the disc.
std::string findGame(const files::path& file) {
  auto ending = extension(file);
  if(ending == ".pkg") return installPackage(file);
  auto name = text(file.filename());
  auto inside = file.parent_path(), disc = inside.parent_path().parent_path();
  std::error_code failure;
  if(name == "PS3_DISC.SFB") return text(file.parent_path());
  if(ending == ".bin" && text(inside.filename()) == "USRDIR" && files::exists(disc / "PS3_GAME", failure)) return text(disc);
  return text(file);
}

std::string explain(game_boot_result result) {
  switch(result) {
    case game_boot_result::firmware_missing:
      return "PlayStation 3 games need the console's firmware. Get PS3UPDAT.PUP from PlayStation's website, put it in the BIOS folder (Settings opens it), and try again.";
    case game_boot_result::firmware_version: return "This game needs newer firmware. Get PS3UPDAT.PUP from PlayStation's website, put it in the BIOS folder (Settings opens it), and try again.";
    case game_boot_result::disc_key_missing: return "This disc image is encrypted. Put its .dkey file, with the same name, next to it and try again.";
    case game_boot_result::disc_key_invalid: return "The .dkey file next to this disc image belongs to another disc.";
    case game_boot_result::decryption_error: return "This game is locked to a licence. Put its .rap file next to it and try again.";
    case game_boot_result::invalid_file_or_folder: case game_boot_result::nothing_to_boot: case game_boot_result::invalid_bdvd_folder:
      return "There is no PlayStation 3 game in this file that RichEMU can start.";
    default: return fmt::format("The game could not be started: %s.", result);
  }
}

void applySettings() {
  Emu.Init();
  auto& video = g_cfg.video;
  video.renderer.set(video_renderer::vulkan);
  video.resolution_scale_percent.set(scale * 100);
  video.vsync.set(vsync_mode::off);
  // The other way first prepares thousands of shaders, which keeps a game waiting for minutes.
  video.shadermode.set(shader_mode::async_recompiler);
  g_cfg.audio.music.set(music_handler::null);
  g_cfg.audio.enable_time_stretching.set(false);
  g_cfg.io.keyboard.set(keyboard_handler::null);
  g_cfg.io.mouse.set(mouse_handler::null);
  g_cfg.io.camera.set(camera_handler::null);
  g_cfg.io.background_input_enabled.set(true);
  g_cfg.misc.autostart.set(true);
  g_cfg.misc.autoexit.set(false);
  g_cfg.misc.prevent_display_sleep.set(false);
  g_cfg.misc.gdb_server.from_string("");
  // Without the console's firmware only people's own programs run, and RPCS3 has to stand in for all of it.
  std::set<std::string> libraries;
  if(utils::get_firmware_version().empty()) for(auto& [name, kind] : g_prx_list) libraries.insert(std::string(name) + ":hle");
  g_cfg.core.libraries_control.set_set(std::move(libraries));
  Emulator::SaveSettings(g_cfg.to_string(), {});
}

bool start(const files::path& file) {
  Emu.Init(); // unpacking the firmware needs the console's drives
  installFirmware();
  if(utils::get_firmware_version().empty() && extension(file) != ".elf") {
    problem = explain(game_boot_result::firmware_missing);
    return false;
  }
  applySettings();
  copyLicences(file);
  auto game = findGame(file);
  if(game.empty()) return false;
  Emu.argv.clear();
  Emu.SetForceBoot(true);
  auto result = Emu.BootGame(game, "", !fs::is_dir(game));
  if(result == game_boot_result::no_errors) return true;
  problem = explain(problem == "firmware" ? game_boot_result::firmware_missing : result);
  return false;
}

void readPads() {
  constexpr int order[] = {RICH_UP, RICH_DOWN, RICH_LEFT, RICH_RIGHT, RICH_CROSS, RICH_CIRCLE, RICH_SQUARE, RICH_TRIANGLE, RICH_L, RICH_R, RICH_L3, RICH_R3, RICH_SELECT, RICH_START};
  auto byte = [](int value) { return (uint8_t)std::clamp((value + 32768) >> 8, 0, 255); };
  std::lock_guard guard(controllerLock);
  for(int player = 0; player < RICH_MAX_PLAYERS; player++) {
    auto& from = rich::pads[player];
    auto& to = controllers[player];
    bool used = player == 0 || to.connected;
    for(size_t n = 0; n < std::size(order); n++) used |= to.pressed[n] = from.buttons[order[n]];
    to.left = from.buttons[RICH_L2] ? 255 : (uint8_t)std::clamp(from.axes[RICH_TRIGGER_L] >> 7, 0, 255);
    to.right = from.buttons[RICH_R2] ? 255 : (uint8_t)std::clamp(from.axes[RICH_TRIGGER_R] >> 7, 0, 255);
    to.sticks[0] = byte(from.x), to.sticks[1] = byte(from.y);
    to.sticks[2] = byte(from.axes[RICH_RIGHT_X]), to.sticks[3] = byte(from.axes[RICH_RIGHT_Y]);
    // The other players' controllers join when they are first used.
    to.connected = used || to.left || to.right;
  }
}

}

richemu::Controller richemu::controller(int player) {
  std::lock_guard guard(controllerLock);
  return controllers[player];
}

void richemu::setRumble(int player, uint8_t strong, uint8_t weak) {
  if(player < RICH_MAX_PLAYERS) rich::pads[player].strong = (uint16_t)(strong * 257), rich::pads[player].weak = (uint16_t)(weak * 257);
}

// RPCS3 calls this while it waits for something that may need the console's thread.
void qt_events_aware_op(int pause, std::function<bool()> operation) {
  while(!operation()) {
    if(isConsoleThread) {
      std::unique_lock guard(workLock);
      workChanged.wait_for(guard, std::chrono::milliseconds(std::max(pause, 1)), [] { return !work.empty(); });
      runWork(guard);
    } else std::this_thread::sleep_for(std::chrono::milliseconds(std::max(pause, 1)));
  }
}

// RPCS3 can't go on after this, and its caller must not go on either.
[[noreturn]] void report_fatal_error(std::string_view reason, bool = false, bool = true) {
  rich_log.error("%s", reason);
  logs::listener::sync_all();
  problem = std::string(reason.substr(0, reason.find('\n')));
  status = 2;
  for(;;) std::this_thread::sleep_for(std::chrono::hours(1));
}

extern "C" {

int rich_load(int system, const char* rom_path, const uint8_t*, size_t) {
  rich_unload();
  if(system != RICH_PS3) return rich::fail("This engine only runs PlayStation 3 games.");
  if(status == 2) return rich::fail("The PlayStation 3 has crashed. Start the game again from the library.");
  auto rom = rich::path(rom_path);
  if(FILE* file = rich::open(rom)) fclose(file);
  else return rich::fail("The game file could not be opened.");
  dataFolder = rich::path(rich::option("data")) / "ps3";
  auto resources = rich::path(rich::option("resources")) / "rpcs3/Icons";
  std::error_code failure;
  files::create_directories(dataFolder, failure);
  if(failure) return rich::fail("The folder " + text(dataFolder) + " could not be made.");
  files::copy(resources, dataFolder / "Icons", files::copy_options::recursive | files::copy_options::update_existing, failure);
  scale = std::clamp(std::atoi(rich::option("ps3_scale", "1").c_str()), 1, 4);
  problem.clear();
  if(!prepare()) return rich::fail(problem);
  {
    std::lock_guard guard(controllerLock);
    for(auto& controller : controllers) controller = {};
    controllers[0].connected = true;
  }
  status = 0, isPausedByUs = false;
  lastAsked = (Clock::now() + std::chrono::hours(1)).time_since_epoch().count(); // not before the first frame
  bool worked = false;
  if(!onConsole([&] { worked = start(rom); }) || !worked) return rich::fail(problem.empty() ? "The game could not be started." : problem);
  isPlaying = true;
  rich::aspect = 16.0 / 9;
  rich::width = 1280, rich::height = 720;
  rich::pixels.assign(1280 * 720, 0xFF000000);
  return 1;
}

void rich_unload(void) {
  if(isPlaying.exchange(false) && status != 2) onConsole([] {
    // Gives the game a moment to finish what it is saving.
    Emu.GracefulShutdown(false, false);
  });
  {
    std::lock_guard guard(pictureLock);
    isFresh = false;
  }
  rich::clear();
}

void rich_reset(void) {
  if(isPlaying && !status) onConsole([] { Emu.Restart(false); });
}

void rich_run_frame(void) {
  if(!isPlaying || status) return;
  // The console runs by the clock, so a frame is a sixtieth of a second however often RichEMU asks.
  constexpr auto period = std::chrono::nanoseconds(16'683'350);
  static Clock::time_point next;
  auto now = Clock::now();
  lastAsked = now.time_since_epoch().count();
  next = std::max(next + period, now - period);
  if(next > now) std::this_thread::sleep_until(next);
  readPads();
  {
    std::lock_guard guard(Sound::currentLock);
    if(Sound::current) Sound::current->take(std::chrono::duration<double>(period).count());
  }
  std::lock_guard guard(pictureLock);
  if(!isFresh) return;
  rich::pixels.swap(fresh);
  rich::width = freshWidth, rich::height = freshHeight, isFresh = false;
  rich::frames++;
}

int rich_status(void) { return status; }
double rich_frame_rate(void) { return 60 / 1.001; }

size_t rich_get_state(uint8_t*, size_t) {
  rich::error = "PlayStation 3 games can't be saved at any point. Save inside the game instead.";
  return 0;
}

int rich_set_state(const uint8_t*, size_t) {
  rich::error = "PlayStation 3 games can't be saved at any point. Save inside the game instead.";
  return 0;
}

// Games save on the console's hard disk, which is a folder in the data folder.
size_t rich_get_save(uint8_t*, size_t) { return 0; }

uint32_t rich_read_memory(uint32_t address, uint8_t* data, uint32_t size) {
  if(!isPlaying || status) return 0;
  uint32_t count = 0;
  for(; count < size && vm::check_addr(address + count); count++) data[count] = *vm::get_super_ptr<u8>(address + count);
  return count;
}

}
