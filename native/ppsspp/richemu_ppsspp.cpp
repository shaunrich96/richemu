#include "ppsspp_config.h"

#include <algorithm>
#include <cstdlib>
#include <cstring>
#include <deque>
#include <functional>
#include <map>
#include <memory>
#include <mutex>
#include <string>
#include <vector>

#include "Common/CPUDetect.h"
#include "Common/File/FileUtil.h"
#include "Common/File/VFS/DirectoryReader.h"
#include "Common/File/VFS/VFS.h"
#include "Common/GPU/GraphicsContext.h"
#include "Common/GPU/Vulkan/VulkanGraphicsContext.h"
#include "Common/GPU/Vulkan/VulkanLoader.h"
#undef Status // from X11, which Vulkan brings along on Linux
#include "Common/GPU/thin3d.h"
#include "Common/Log/LogManager.h"
#include "Common/Net/Resolve.h"
#include "Common/System/NativeApp.h"
#include "Common/System/Request.h"
#include "Common/System/System.h"
#include "Common/Thread/ThreadManager.h"
#include "Common/TimeUtil.h"
#include "Core/Config.h"
#include "Core/ConfigValues.h"
#include "Core/Core.h"
#include "Core/CoreParameter.h"
#include "Core/CoreTiming.h"
#include "Core/FrameTiming.h"
#include "Core/HLE/sceCtrl.h"
#include "Core/HLE/sceUtility.h"
#include "Core/MemMap.h"
#include "Core/SaveState.h"
#include "Core/System.h"
#include "GPU/Common/GPUDebugInterface.h"
#include "GPU/GPUCommon.h"

#include <richemu_core.h>

#if defined(__APPLE__)
#include <dlfcn.h>
#endif

namespace {

constexpr int SampleRate = 44100;
constexpr double FrameRate = 60000.0 / 1001.0;
constexpr uint32_t UserMemory = 0x08000000;

struct Host {
	std::map<std::string, std::string> options;
	std::string error;
	bool initialized = false, loaded = false, frameOpen = false;
	std::unique_ptr<VulkanGraphicsContext> graphics;
	Draw::DrawContext *draw = nullptr;
	CoreParameter parameter;
	double clock = 0;  // emulated time the next frame should end at, in microseconds

	std::vector<uint32_t> pixels;
	uint32_t width = 480, height = 272;
	uint64_t frames = 0;

	std::mutex audioLock;
	std::deque<int16_t> audio;

	bool buttons[RICH_BUTTON_COUNT] = {};
	int x = 0, y = 0;

	std::string Option(const char *name, const char *fallback) {
		auto found = options.find(name);
		return found == options.end() ? fallback : found->second;
	}
} host;

const std::pair<int, u32> ButtonBits[] = {
	{RICH_UP, CTRL_UP}, {RICH_DOWN, CTRL_DOWN}, {RICH_LEFT, CTRL_LEFT}, {RICH_RIGHT, CTRL_RIGHT},
	{RICH_CROSS, CTRL_CROSS}, {RICH_CIRCLE, CTRL_CIRCLE}, {RICH_SQUARE, CTRL_SQUARE}, {RICH_TRIANGLE, CTRL_TRIANGLE},
	{RICH_L, CTRL_LTRIGGER}, {RICH_R, CTRL_RTRIGGER}, {RICH_SELECT, CTRL_SELECT}, {RICH_START, CTRL_START},
};

const DisplayLayoutConfig &Layout() { return g_Config.GetDisplayLayoutConfig(DeviceOrientation::Landscape); }

void OpenFrame() {
	host.draw->BeginFrame(Draw::DebugFlags::NONE);
	if (gpu) gpu->BeginHostFrame(Layout());
	host.frameOpen = true;
}

void CloseFrame() {
	if (!host.frameOpen) return;
	if (gpu) gpu->EndHostFrame();
	host.draw->EndFrame();
	host.draw->Present(Draw::PresentMode::FIFO);
	host.frameOpen = false;
}

// Copies what the PSP's screen shows. Must run inside an open frame.
void CapturePicture() {
	GPUDebugBuffer buffer;
	if (!gpu || !gpu->GetCurrentFramebuffer(buffer, GPU_DBG_FRAMEBUF_DISPLAY, -1)) return;
	const uint32_t scale = std::max(1, (int)buffer.GetScaleFactor());
	const uint32_t width = 480 * scale, height = 272 * scale;
	const uint32_t stride = buffer.GetStride(), rows = std::min(height, (uint32_t)buffer.GetHeight());
	const uint32_t columns = std::min(width, stride);
	host.pixels.assign((size_t)width * height, 0xff000000);
	for (uint32_t y = 0; y < rows; y++) {
		const uint32_t row = buffer.GetFlipped() ? buffer.GetHeight() - 1 - y : y;
		const auto *p32 = (const uint32_t *)buffer.GetData() + (size_t)row * stride;
		const auto *p16 = (const uint16_t *)buffer.GetData() + (size_t)row * stride;
		uint32_t *out = host.pixels.data() + (size_t)y * width;
		switch (buffer.GetFormat()) {
		case GPU_DBG_FORMAT_8888:  // red in the low byte
			for (uint32_t x = 0; x < columns; x++)
				out[x] = 0xff000000 | (p32[x] & 0xff) << 16 | (p32[x] & 0xff00) | (p32[x] >> 16 & 0xff);
			break;
		case GPU_DBG_FORMAT_8888_BGRA:
			for (uint32_t x = 0; x < columns; x++) out[x] = 0xff000000 | p32[x];
			break;
		case GPU_DBG_FORMAT_565:
			for (uint32_t x = 0; x < columns; x++) {
				uint32_t r = p16[x] & 31, g = p16[x] >> 5 & 63, b = p16[x] >> 11;
				out[x] = 0xff000000 | (r << 3 | r >> 2) << 16 | (g << 2 | g >> 4) << 8 | (b << 3 | b >> 2);
			}
			break;
		case GPU_DBG_FORMAT_5551:
			for (uint32_t x = 0; x < columns; x++) {
				uint32_t r = p16[x] & 31, g = p16[x] >> 5 & 31, b = p16[x] >> 10 & 31;
				out[x] = 0xff000000 | (r << 3 | r >> 2) << 16 | (g << 3 | g >> 2) << 8 | (b << 3 | b >> 2);
			}
			break;
		case GPU_DBG_FORMAT_4444:
			for (uint32_t x = 0; x < columns; x++)
				out[x] = 0xff000000 | (p16[x] & 15) * 17 << 16 | (p16[x] >> 4 & 15) * 17 << 8 | (p16[x] >> 8 & 15) * 17;
			break;
		default:
			return;
		}
	}
	host.width = width, host.height = height;
	host.frames++;
}

void UseBundledVulkan() {
#if defined(__APPLE__)
	// macOS has no Vulkan of its own; use the copy that sits beside this library.
	Dl_info info;
	if (!dladdr((void *)&rich_load, &info)) return;
	std::string path = info.dli_fname;
	path = path.substr(0, path.rfind('/') + 1) + "libMoltenVK.dylib";
	setenv("RICHEMU_VULKAN_LIBRARY", path.c_str(), 0);
	setenv("MVK_CONFIG_LOG_LEVEL", "1", 0);
#endif
}

bool InitializeOnce() {
	if (host.initialized) return true;
	TimeInit();
	g_Config.Init();
	net::Init();
	g_logManager.Init(&g_Config.bEnableLogging, false);
	const bool log = getenv("RICHEMU_LOG") != nullptr;
	for (int i = 0; i < (int)Log::NUMBER_OF_LOGS; i++) {
		g_logManager.SetEnabled((Log)i, log);
		g_logManager.SetLogLevel((Log)i, LogLevel::LWARNING);
	}
	if (log) g_logManager.EnableOutput(LogOutput::Printf);
	g_threadManager.Init(cpu_info.num_cores, cpu_info.logical_cpu_count);

	const int scale = std::clamp(atoi(host.Option("psp_scale", "1").c_str()), 1, 8);
	g_Config.RestoreDefaults(RestoreSettingsBits::SETTINGS | RestoreSettingsBits::CONTROLS | RestoreSettingsBits::RECENT, false);
	g_Config.bEnableLogging = log;
	g_Config.bEnableSound = true;
	g_Config.bFirstRun = false;
	g_Config.bSoftwareRendering = false;
	g_Config.iGPUBackend = (int)GPUBackend::VULKAN;
	g_Config.iInternalResolution = scale;
	g_Config.bReplaceTextures = host.Option("hd_textures", "") == "1";
	g_Config.iTexScalingLevel = g_Config.bReplaceTextures ? 3 : 1; // sharpens what no pack replaces
	g_Config.iTexScalingType = 0; // xBRZ
	g_Config.bSaveNewTextures = false;
	g_Config.bAutoUpgradeFirmware = false;
	g_Config.bEnableWlan = false;
	g_Config.iLanguage = PSP_SYSTEMPARAM_LANGUAGE_ENGLISH;
	g_Config.iButtonPreference = PSP_SYSTEMPARAM_BUTTON_CROSS;
	g_Config.sNickName = "RichEMU";

	const Path data(host.Option("data", "."));
	g_Config.memStickDirectory = data;
	g_Config.internalDataDirectory = data;
	File::CreateFullPath(data);
	CreateSysDirectories();
	g_Config.nandRootDirectory = GetSysDirectory(DIRECTORY_NAND);
	g_VFS.Register("", new DirectoryReader(Path(host.Option("resources", ".")) / "ppsspp"));

	UseBundledVulkan();
	auto graphics = std::make_unique<VulkanGraphicsContext>();
	graphics->SetOffscreen(480 * scale, 272 * scale);
	std::string message;
	if (!graphics->InitAPI(nullptr, &g_Config.sVulkanDevice, &message) ||
		!graphics->InitSurface((WindowSystem)0, nullptr, nullptr, &message)) {
		host.error = "PSP games need a graphics card with Vulkan support. Updating your graphics driver may help.";
		return false;
	}
	host.graphics = std::move(graphics);
	host.draw = host.graphics->GetDrawContext();

	host.parameter = CoreParameter();
	host.parameter.cpuCore = CPUCore::JIT;
	host.parameter.bUseVertexDecoderJit = true;
	host.parameter.gpuCore = GPUCORE_VULKAN;
	host.parameter.graphicsContext = host.graphics.get();
	host.parameter.enableSound = true;
	host.parameter.headLess = true;
	host.parameter.loadGameConfigs = false;
	host.parameter.fastForward = true;  // the app paces frames itself
	host.parameter.nandRoot = g_Config.nandRootDirectory;
	host.parameter.renderScaleFactor = scale;
	host.parameter.renderWidth = host.parameter.pixelWidth = 480 * scale;
	host.parameter.renderHeight = host.parameter.pixelHeight = 272 * scale;
	UpdateUIState(UISTATE_INGAME);
	host.initialized = true;
	return true;
}

bool Boot() {
	std::string message;
	if (PSP_InitStart(host.parameter)) {
		while (PSP_InitUpdate(&message) == BootState::Booting) sleep_ms(1, "richemu-boot");
	}
	if (!PSP_IsInited()) {
		PSP_Shutdown(false);
		host.error = message.empty() ? "This file is not a valid PSP game, or it is damaged." : "This PSP game could not be started. " + message;
		return false;
	}
	host.clock = (double)CoreTiming::GetGlobalTimeUs();
	host.loaded = true;
	OpenFrame();
	coreState = CORE_RUNNING_CPU;
	return true;
}

}  // namespace

// What PPSSPP expects its application to provide.
void NativeFrame(GraphicsContext *) {}
void NativeResized() {}
bool NativeSaveSecret(std::string_view, std::string_view) { return false; }
std::string NativeLoadSecret(std::string_view) { return ""; }
void System_LaunchUrl(LaunchUrlType, std::string_view) {}
std::string System_GetProperty(SystemProperty) { return ""; }
std::vector<std::string> System_GetPropertyStringVec(SystemProperty) { return {}; }
int64_t System_GetPropertyInt(SystemProperty prop) {
	switch (prop) {
	case SYSPROP_SYSTEMVERSION: return 31;
	case SYSPROP_AUDIO_SAMPLE_RATE: return SampleRate;
	case SYSPROP_AUDIO_FRAMES_PER_BUFFER: return 512;
	default: return -1;
	}
}
float System_GetPropertyFloat(SystemProperty) { return -1.0f; }
bool System_GetPropertyBool(SystemProperty prop) { return prop == SYSPROP_IS_HEADLESS || prop == SYSPROP_CAN_JIT; }
void System_Notify(SystemNotification) {}
void System_PostUIMessage(UIMessage, std::string_view) {}
void System_RunOnMainThread(std::function<void()>) {}
std::vector<std::string> System_GetCameraDeviceList() { return {}; }
void System_AskForPermission(SystemPermission) {}
PermissionStatus System_GetPermissionStatus(SystemPermission) { return PERMISSION_STATUS_GRANTED; }
void System_AudioGetDebugStats(char *buf, size_t size) { if (buf && size) buf[0] = '\0'; }
bool System_MakeRequest(SystemRequestType, int, const std::string &, const std::string &, int64_t, int64_t) { return false; }
void System_AudioClear() {
	std::lock_guard<std::mutex> guard(host.audioLock);
	host.audio.clear();
}
void System_AudioPushSamples(const s32 *audio, int numSamples, float volume) {
	if (!audio) return;
	std::lock_guard<std::mutex> guard(host.audioLock);
	// Never hold more than half a second if nobody is listening.
	if (host.audio.size() > SampleRate) host.audio.clear();
	for (int i = 0; i < numSamples * 2; i++) host.audio.push_back((int16_t)std::clamp((int)(audio[i] * volume), -32768, 32767));
}

extern "C" {

int rich_api_version(void) { return RICH_API_VERSION; }
const char *rich_last_error(void) { return host.error.c_str(); }
void rich_set_option(const char *name, const char *value) { host.options[name] = value; }

int rich_load(int system, const char *rom_path, const uint8_t *, size_t) {
	rich_unload();
	host.error.clear();
	if (system != RICH_PSP) { host.error = "This engine does not run that system."; return 0; }
	const Path rom{std::string(rom_path)};
	if (!File::Exists(rom)) { host.error = "The game file could not be opened."; return 0; }
	if (!InitializeOnce()) return 0;
	host.parameter.fileToStart = rom;
	return Boot();
}

void rich_unload(void) {
	if (!host.loaded) return;
	CloseFrame();
	PSP_Shutdown(true);
	host.loaded = false;
	host.pixels.clear();
	host.frames = 0;
	std::fill(std::begin(host.buttons), std::end(host.buttons), false);
	host.x = host.y = 0;
	System_AudioClear();
}

void rich_reset(void) {
	if (!host.loaded) return;
	const auto rom = host.parameter.fileToStart.ToString();
	rich_load(RICH_PSP, rom.c_str(), nullptr, 0);
}

void rich_run_frame(void) {
	if (!host.loaded) return;
	u32 pressed = 0, released = 0;
	for (auto &[button, bit] : ButtonBits) (host.buttons[button] ? pressed : released) |= bit;
	__CtrlUpdateButtons(pressed, released);
	__CtrlSetAnalogXY(CTRL_STICK_LEFT, host.x / 32767.0f, -host.y / 32767.0f);

	host.clock += 1000000.0 / FrameRate;
	const double now = (double)CoreTiming::GetGlobalTimeUs();
	// Loading a state moves the console's clock; follow it instead of racing to catch up.
	if (host.clock - now > 100000 || now - host.clock > 100000) host.clock = now + 1000000.0 / FrameRate;
	// Loading a state or clearing translated code leaves a request to enter the processor afresh.
	if (coreState == CORE_REENTER_DISPATCH) coreState = CORE_RUNNING_CPU;
	while (coreState == CORE_RUNNING_CPU) {
		const double left = host.clock - (double)CoreTiming::GetGlobalTimeUs();
		if (left < 1) break;
		PSP_RunLoopFor((int)usToCycles((s64)left + 1));
		if (coreState == CORE_REENTER_DISPATCH) coreState = CORE_RUNNING_CPU;
		if (coreState != CORE_NEXTFRAME) continue;
		coreState = CORE_RUNNING_CPU;
		CapturePicture();
		CloseFrame();
		g_frameTiming.PostSubmit();
		OpenFrame();
	}
}

int rich_status(void) {
	if (!host.loaded || coreState == CORE_RUNTIME_ERROR || coreState == CORE_STEPPING_CPU) return 2;
	return coreState == CORE_POWERDOWN ? 1 : 0;
}

double rich_frame_rate(void) { return FrameRate; }
int rich_sample_rate(void) { return SampleRate; }

void rich_get_video(rich_video *out) {
	const bool ready = !host.pixels.empty();
	*out = {host.pixels.data(), ready ? host.width : 0, ready ? host.height : 0, host.width * 4, 480.0 / 272.0, host.frames};
}

int rich_read_audio(int16_t *samples, int max_frames) {
	std::lock_guard<std::mutex> guard(host.audioLock);
	const int count = std::min<int>(max_frames, (int)host.audio.size() / 2);
	std::copy_n(host.audio.begin(), count * 2, samples);
	host.audio.erase(host.audio.begin(), host.audio.begin() + count * 2);
	return count;
}

void rich_set_button(int player, int button, int pressed) {
	if (player == 0 && button >= 0 && button < RICH_BUTTON_COUNT) host.buttons[button] = pressed != 0;
}
void rich_set_stick(int player, int x, int y) { if (player == 0) host.x = x, host.y = y; }
void rich_set_axis(int, int, int) {}
void rich_set_pointer(int, double, double, int) {}
void rich_get_rumble(int, uint16_t *strong, uint16_t *weak) { *strong = *weak = 0; }

size_t rich_get_state(uint8_t *data, size_t capacity) {
	if (!host.loaded) return 0;
	std::vector<u8> state;
	if (SaveState::SaveToRam(state) != CChunkFileReader::ERROR_NONE) return 0;
	if (data && capacity >= state.size()) memcpy(data, state.data(), state.size());
	return state.size();
}

int rich_set_state(const uint8_t *data, size_t size) {
	if (!host.loaded) return 0;
	std::vector<u8> state(data, data + size);
	std::string message;
	if (size >= 64 && SaveState::LoadFromRam(state, &message) == CChunkFileReader::ERROR_NONE) return 1;
	host.error = "This save state does not match this game or this version of RichEMU.";
	return 0;
}

// PSP games save to the memory stick folder themselves.
size_t rich_get_save(uint8_t *, size_t) { return 0; }

uint32_t rich_read_memory(uint32_t address, uint8_t *data, uint32_t size) {
	if (!host.loaded || !Memory::IsValidRange(UserMemory + address, size)) return 0;
	Memory::MemcpyUnchecked(data, UserMemory + address, size);
	return size;
}

}
