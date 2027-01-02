// Dreamcast, through Flycast. Needs no BIOS, but uses a real one if the person has it.
#include <richemu_host.hpp>

#include "types.h"
#include "audio/audiostream.h"
#include "cfg/option.h"
#include "cheats.h"
#include "emulator.h"
#include "hw/maple/maple_cfg.h"
#include "hw/maple/maple_devs.h"
#include "hw/maple/maple_if.h"
#include "hw/mem/addrspace.h"
#include "hw/pvr/Renderer_if.h"
#include "hw/sh4/sh4_if.h"
#include "hw/sh4/sh4_mem.h"
#include "input/gamepad.h"
#include "LogManager.h"
#include "oslib/i18n.h"
#include "oslib/oslib.h"
#include "rend/vulkan/vulkan_context.h"
#include "serialize.h"
#include "stdclass.h"

#include <cstdarg>
#include <nowide/cstdio.hpp>

#if defined(_WIN32)
#include <windows.h>
#else
#include <dlfcn.h>
#endif

// What Flycast expects its front end to have: the state of all controllers.
u32 kcode[4] = {~0u, ~0u, ~0u, ~0u}, vks[4];
u16 rt[4], lt[4], rt2[4], lt2[4];
s16 joyx[4], joyy[4], joyrx[4], joyry[4], joy3x[4], joy3y[4];
u8 mo_buttons[4] = {0xff, 0xff, 0xff, 0xff}, kb_key[4][6], kb_shift[4];
float mo_x_delta[4], mo_y_delta[4], mo_wheel_delta[4];
s32 mo_x_abs[4], mo_y_abs[4];
std::mutex relPosMutex;

namespace {

constexpr size_t SaveSize = 128 * 1024;  // one memory card
double frameRate = 59.94, pictureAspect = 4.0 / 3.0;
bool loaded, crashed, vblank;
std::string notice;  // the last thing Flycast wanted to tell the person
std::chrono::steady_clock::time_point rumbleEnd[4];

std::string folder() { return rich::option("data", ".") + "/dreamcast"; }
std::string cardPath(const std::string& port) { return folder() + "/card-" + port + ".bin"; }

// A graphics card without a window. Flycast draws into a picture on the card, which is then copied out.
struct Graphics {
  vk::Instance instance;
  vk::PhysicalDevice gpu;
  vk::Device device;
  vk::Queue queue;
  vk::UniqueCommandPool pool;
  vk::UniqueCommandBuffer commands;
  vk::UniqueFence fence;
  vk::UniqueBuffer buffer;
  vk::UniqueDeviceMemory memory;
  const uint32_t* mapped = nullptr;
  size_t size = 0;
  unsigned index = 0;
  retro_hw_render_interface_vulkan bridge{};

  bool start(std::string& problem) {
    if(device) return true;
    PFN_vkGetInstanceProcAddr find = nullptr;
#if defined(_WIN32)
    if(auto library = LoadLibraryA("vulkan-1.dll")) find = (PFN_vkGetInstanceProcAddr)(void*)GetProcAddress(library, "vkGetInstanceProcAddr");
#else
    auto library = dlopen("libvulkan.so.1", RTLD_NOW);
    if(!library) library = dlopen("libvulkan.so", RTLD_NOW);  // its name on Android
    if(library) find = (PFN_vkGetInstanceProcAddr)dlsym(library, "vkGetInstanceProcAddr");
#endif
    problem = "Dreamcast games need a graphics card with Vulkan support. Updating the graphics driver may help.";
    if(!find) return false;
    try {
      VULKAN_HPP_DEFAULT_DISPATCHER.init(find);
      vk::InstanceCreateInfo info({}, (const vk::ApplicationInfo*)VkGetApplicationInfo());
      instance = vk::createInstance(info);
      VULKAN_HPP_DEFAULT_DISPATCHER.init(instance);
      if(instance.enumeratePhysicalDevices().empty()) return false;
      retro_vulkan_context context{};
      if(!VkCreateDevice(&context, instance, nullptr, nullptr, find, nullptr, 0, nullptr, 0, nullptr)) return false;
      gpu = context.gpu, device = context.device, queue = context.queue;
      pool = device.createCommandPoolUnique({vk::CommandPoolCreateFlagBits::eResetCommandBuffer, context.queue_family_index});
      commands = std::move(device.allocateCommandBuffersUnique({*pool, vk::CommandBufferLevel::ePrimary, 1})[0]);
      fence = device.createFenceUnique({});
      bridge.interface_type = RETRO_HW_RENDER_INTERFACE_VULKAN;
      bridge.interface_version = RETRO_HW_RENDER_INTERFACE_VULKAN_VERSION;
      bridge.handle = this;
      bridge.instance = instance, bridge.gpu = gpu, bridge.device = device, bridge.queue = queue;
      bridge.queue_index = context.queue_family_index;
      bridge.get_device_proc_addr = VULKAN_HPP_DEFAULT_DISPATCHER.vkGetDeviceProcAddr;
      bridge.get_instance_proc_addr = find;
      bridge.get_sync_index = [](void* handle) { return ((Graphics*)handle)->index; };
      bridge.get_sync_index_mask = [](void*) { return 3u; };
      bridge.lock_queue = bridge.unlock_queue = [](void*) {};
      return true;
    } catch(const std::exception& e) {
      problem += std::string(" (") + e.what() + ")";
      return false;
    }
  }

  void reserve(size_t needed) {
    if(size >= needed) return;
    mapped = nullptr, buffer.reset(), memory.reset();
    buffer = device.createBufferUnique({{}, needed, vk::BufferUsageFlagBits::eTransferDst});
    const auto wants = device.getBufferMemoryRequirements(*buffer);
    const auto types = gpu.getMemoryProperties();
    using Flag = vk::MemoryPropertyFlagBits;
    int best = -1;
    for(uint32_t i = 0; i < types.memoryTypeCount; i++) {
      const auto flags = types.memoryTypes[i].propertyFlags;
      if(!(wants.memoryTypeBits >> i & 1) || (flags & (Flag::eHostVisible | Flag::eHostCoherent)) != (Flag::eHostVisible | Flag::eHostCoherent)) continue;
      if(best < 0 || flags & Flag::eHostCached) best = (int)i;  // reading back is slow without this
      if(flags & Flag::eHostCached) break;
    }
    if(best < 0) throw std::runtime_error("no memory to copy the picture to");
    memory = device.allocateMemoryUnique({wants.size, (uint32_t)best});
    device.bindBufferMemory(*buffer, *memory, 0);
    mapped = (const uint32_t*)device.mapMemory(*memory, 0, VK_WHOLE_SIZE);
    size = needed;
  }

  void copy(vk::Image image, uint32_t width, uint32_t height) {
    reserve((size_t)width * height * 4);
    commands->begin({vk::CommandBufferUsageFlagBits::eOneTimeSubmit});
    const vk::ImageSubresourceRange all(vk::ImageAspectFlagBits::eColor, 0, 1, 0, 1);
    using Stage = vk::PipelineStageFlagBits; using Access = vk::AccessFlagBits; using Layout = vk::ImageLayout;
    commands->pipelineBarrier(Stage::eColorAttachmentOutput, Stage::eTransfer, {}, nullptr, nullptr, vk::ImageMemoryBarrier(Access::eColorAttachmentWrite,
      Access::eTransferRead, Layout::eShaderReadOnlyOptimal, Layout::eTransferSrcOptimal, VK_QUEUE_FAMILY_IGNORED, VK_QUEUE_FAMILY_IGNORED, image, all));
    commands->copyImageToBuffer(image, Layout::eTransferSrcOptimal, *buffer,
      vk::BufferImageCopy(0, 0, 0, {vk::ImageAspectFlagBits::eColor, 0, 0, 1}, {}, {width, height, 1}));
    commands->pipelineBarrier(Stage::eTransfer, Stage::eColorAttachmentOutput | Stage::eHost, {}, vk::MemoryBarrier(Access::eTransferWrite, Access::eHostRead), nullptr,
      vk::ImageMemoryBarrier(Access::eTransferRead, Access::eColorAttachmentWrite, Layout::eTransferSrcOptimal, Layout::eShaderReadOnlyOptimal,
        VK_QUEUE_FAMILY_IGNORED, VK_QUEUE_FAMILY_IGNORED, image, all));
    commands->end();
    queue.submit(vk::SubmitInfo({}, {}, *commands), *fence);
    if(device.waitForFences(*fence, true, 5'000'000'000) != vk::Result::eSuccess) throw std::runtime_error("the graphics card stopped answering");
    device.resetFences(*fence);
    rich::width = width, rich::height = height;
    rich::pixels.resize((size_t)width * height);
    for(size_t i = 0; i < rich::pixels.size(); i++) {
      const uint32_t color = mapped[i];  // red in the low byte
      rich::pixels[i] = 0xff000000 | (color & 0xff) << 16 | (color & 0xff00) | (color >> 16 & 0xff);
    }
    index ^= 1;
  }
};
// Never destroyed: at exit the graphics driver may already be gone.
Graphics& graphics = *new Graphics;

void rumble(u32 port, float power, float, u32 duration) {
  if(port >= 4) return;
  rich::pads[port].strong = rich::pads[port].weak = (uint16_t)(std::clamp(power, 0.0f, 1.0f) * 65535);
  rumbleEnd[port] = std::chrono::steady_clock::now() + std::chrono::milliseconds(duration);
}

void onVblank(Event, void*) {
  vblank = true;
  emu.getSh4Executor()->Stop();
}

// These are forgotten whenever Flycast loads a game.
void configure() {
  config::ThreadedRendering = false;
  config::DSPEnabled = true;
  config::CustomTextures = rich::option("hd_textures") == "1";
  config::TextureUpscale.override(rich::option("hd_textures") == "1" ? 4 : 1);  // sharpens what no pack replaces
  config::RendererType = RenderType::Vulkan;
  config::RenderResolution = 480 * std::clamp(atoi(rich::option("dreamcast_scale", "1").c_str()), 1, 6);
  config::Widescreen = config::WidescreenGameHacks = false;
  if(rich::option("dreamcast_widescreen") == "1") {
    // Flycast knows how to make some games draw a wide picture themselves. For the others it shows what lies beside the usual one.
    config::WidescreenGameHacks = true;
    cheatManager.reset(settings.content.gameId);
    if(cheatManager.isWidescreen()) config::ScreenStretching.override(134);  // 4:3 to 16:9
    else config::Widescreen = true;
  }
  for(int port = 0; port < 4; port++) {
    config::MapleMainDevices[port] = MDT_SegaController;
    config::MapleExpansionDevices[port][0] = port == 0 ? MDT_SegaVMU : MDT_None;
    config::MapleExpansionDevices[port][1] = MDT_PurupuruPack;
  }
}

bool isDisc(const std::filesystem::path& file) {
  auto type = file.extension().string();
  for(auto& c : type) c = (char)tolower((unsigned char)c);
  return type == ".gdi" || type == ".cdi" || type == ".chd" || type == ".cue" || type == ".iso" || type == ".elf";
}

}

void richemu_present(VkImage image, uint32_t width, uint32_t height, float aspect) {
  graphics.copy(image, width, height);
  pictureAspect = aspect > 0 ? aspect : 4.0 / 3.0;
}

// Calls that Flycast makes to its front end.
bool retro_refresh_av_info(double rate) {
  if(rate > 40 && rate < 70) frameRate = rate;
  return true;
}
void retro_resize_renderer(int, int, float) {}
void retro_rend_present() {}
void os_notify(const char* message, int, const char*) { notice = message; }
void WriteSample(s16 right, s16 left) {
  const int16_t samples[] = {left, right};
  rich::pushAudio(samples, 1);
}
void fatal_error(const char* text, ...) {
  char message[1024];
  va_list values;
  va_start(values, text);
  vsnprintf(message, sizeof(message), text, values);
  va_end(values);
  notice = message;
}
void os_DebugBreak() { throw FlycastException(notice); }  // ends the game, not RichEMU
void InitAudio() {}
void TermAudio() {}
void StartAudioRecording(bool) {}
u32 RecordAudio(void*, u32) { return 0; }
void StopAudioRecording() {}
#if defined(_WIN32)
void os_SetThreadName(const char*) {}
#endif

void os_UpdateInputState() {
  constexpr std::pair<int, u32> Buttons[] = {{RICH_UP, DC_DPAD_UP}, {RICH_DOWN, DC_DPAD_DOWN}, {RICH_LEFT, DC_DPAD_LEFT}, {RICH_RIGHT, DC_DPAD_RIGHT},
    {RICH_A, DC_BTN_A}, {RICH_B, DC_BTN_B}, {RICH_X, DC_BTN_X}, {RICH_Y, DC_BTN_Y}, {RICH_C, DC_BTN_C}, {RICH_Z, DC_BTN_Z}, {RICH_START, DC_BTN_START}};
  for(int port = 0; port < 4; port++) {
    const auto& pad = rich::pads[port];
    u32 pressed = 0;
    for(auto [button, bit] : Buttons) if(pad.buttons[button]) pressed |= bit;
    kcode[port] = ~pressed;
    joyx[port] = (s16)std::clamp(pad.x, -32768, 32767), joyy[port] = (s16)std::clamp(pad.y, -32768, 32767);
    auto trigger = [&](int axis, int button) { return (u16)(pad.buttons[button] ? 65535 : std::clamp(pad.axes[axis], 0, 32767) * 2); };
    lt[port] = trigger(RICH_TRIGGER_L, RICH_L), rt[port] = trigger(RICH_TRIGGER_R, RICH_R);
  }
}

namespace hostfs {

std::string getVmuPath(const std::string& port, bool) { return cardPath(port); }
std::string getArcadeFlashPath() { return folder() + "/arcade"; }

// Flycast asks for "%boot.bin;%boot.bin.bin;..." where % stands for the prefix "dc_".
std::string findFlash(const std::string& prefix, const std::string& names) {
  for(const auto& root : {rich::option("system"), folder()}) {
    if(root.empty()) continue;
    for(size_t at = 0; at <= names.size();) {
      size_t end = std::min(names.find(';', at), names.size());
      auto name = names.substr(at, end - at);
      if(!name.empty() && name[0] == '%') name = prefix + name.substr(1);
      std::error_code problem;
      if(!name.empty() && std::filesystem::is_regular_file(rich::path(root + "/" + name), problem)) return root + "/" + name;
      at = end + 1;
    }
  }
  return "";
}

std::string getFlashSavePath(const std::string& prefix, const std::string& name) { return folder() + "/" + prefix + name; }
std::string findNaomiBios(const std::string&) { return ""; }
std::string getSavestatePath(int, bool) { return ""; }
std::string getShaderCachePath(const std::string& name) { return folder() + "/" + name; }
std::string getTextureLoadPath(const std::string& game) { return folder() + "/textures/" + rich::option("game", game.c_str()) + "/"; }
std::string getTextureDumpPath() { return folder() + "/textures/"; }
std::string getScreenshotsPath() { return folder(); }
void saveScreenshot(const std::string&, const std::vector<u8>&) {}

}

namespace i18n { std::string getCurrentLocale() { return "en"; } }

extern "C" {

int rich_load(int system, const char* rom_path, const uint8_t* save, size_t save_size) {
  rich_unload();
  rich::error.clear();
  rich::sampleRate = 44100;
  if(system != RICH_DREAMCAST) return rich::fail("This engine does not run that system.");
  if(save_size && save_size != SaveSize) return rich::fail("The save file for this game is damaged.");
  const auto file = rich::path(rom_path);
  std::error_code problem;
  if(!std::filesystem::is_regular_file(file, problem)) return rich::fail("The game file could not be opened.");
  if(!isDisc(file)) return rich::fail("This is not a valid game disc for the Dreamcast.");

  std::filesystem::create_directories(rich::path(folder()), problem);
  const auto card = rich::path(cardPath("A1"));
  std::filesystem::remove(card, problem);
  if(save_size) {
    FILE* out = nowide::fopen(cardPath("A1").c_str(), "wb");
    const bool written = out && fwrite(save, 1, save_size, out) == save_size;
    if(out) fclose(out);
    if(!written) return rich::fail("The memory card could not be written to " + folder() + ".");
  }

  std::string reason;
  if(!graphics.start(reason)) return rich::fail(reason);
  static bool prepared = false;
  if(!prepared) {
    LogManager::Init(nullptr);
    config::Settings::instance().setRetroEnvironment([](unsigned, void*) { return false; });
    if(!addrspace::reserve()) return rich::fail("There is not enough memory to start this game.");
    os_InstallFaultHandler();
    MapleConfigMap::UpdateVibration = rumble;
    i18n::init();
    EventManager::listen(Event::VBlank, onVblank);
    prepared = true;
  }
  try {
    notice.clear();
    loaded = true;  // from here on there is something to unload
    emu.loadGame(rom_path);
    if(settings.content.path.empty()) return rich::fail("This is not a valid game disc for the Dreamcast, or it is damaged.");
    configure();
    mcfg_DestroyDevices();
    mcfg_CreateDevices();
    VulkanContext::Create(&graphics.bridge);
    rend_init_renderer();
    emu.start();
  } catch(const std::exception& e) {
    return rich::fail(std::string("This is not a valid game disc for the Dreamcast, or a part of it is missing. (") + e.what() + ")");
  }
  return 1;
}

void rich_unload(void) {
  if(loaded) {
    try { emu.stop(); } catch(const std::exception&) {}
    emu.unloadGame();
    mcfg_DestroyDevices();
    rend_term_renderer();
    GraphicsContext::Term();
  }
  loaded = crashed = false;
  frameRate = 59.94;
  rich::clear();
}

void rich_reset(void) { if(loaded && !crashed) emu.requestReset(); }

void rich_run_frame(void) {
  if(!loaded || crashed) return;
  const auto now = std::chrono::steady_clock::now();
  for(int port = 0; port < 4; port++) if(now >= rumbleEnd[port]) rich::pads[port].strong = rich::pads[port].weak = 0;
  // Flycast also stops when a picture is finished, which can be in the middle of a frame.
  vblank = false;
  try {
    for(int i = 0; i < 10 && !vblank; i++) if(!emu.render()) break;
  } catch(const std::exception& e) {
    rich::error = e.what();
    crashed = true;
  }
  rich::aspect = pictureAspect;
  rich::frames++;
}

int rich_status(void) { return loaded && !crashed ? 0 : 2; }
double rich_frame_rate(void) { return frameRate; }

size_t rich_get_state(uint8_t* data, size_t capacity) {
  if(!loaded || crashed) return 0;
  try {
    Serializer measure;
    dc_serialize(measure);
    if(!data || capacity < measure.size()) return measure.size();
    Serializer out(data, capacity);
    dc_serialize(out);
    return out.size();
  } catch(const std::exception&) { return 0; }
}

int rich_set_state(const uint8_t* data, size_t size) {
  if(!loaded || crashed) return 0;
  const size_t expected = rich_get_state(nullptr, 0);
  std::vector<uint8_t> before(expected);
  rich_get_state(before.data(), before.size());
  emu.stop();
  auto load = [](const uint8_t* from, size_t length) {
    try {
      Deserializer in(from, length);
      emu.loadstate(in);
      return true;
    } catch(const std::exception&) { return false; }
  };
  const bool good = load(data, size);
  if(!good) load(before.data(), before.size());  // a damaged state may have been loaded halfway
  emu.start();
  if(!good) rich::error = "This save state does not match this game or this version of RichEMU.";
  return good;
}

size_t rich_get_save(uint8_t* data, size_t capacity) {
  if(!loaded || !MapleDevices[0][0]) return 0;
  size_t size = 0;
  const void* card = MapleDevices[0][0]->getData(size);
  if(size != SaveSize) return 0;
  if(data && capacity >= size) memcpy(data, card, size);
  return size;
}

uint32_t rich_read_memory(uint32_t address, uint8_t* data, uint32_t size) {
  if(!loaded || address >= RAM_SIZE) return 0;
  size = std::min<uint32_t>(size, RAM_SIZE - address);
  memcpy(data, &mem_b[address], size);
  return size;
}

}
