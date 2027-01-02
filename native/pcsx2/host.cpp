// What PCSX2 asks of the program around it and RichEMU has no use for: windows, dialogs, lists of games, hotkeys.
#include "common/Console.h"
#include "common/ProgressCallback.h"

#include "pcsx2/PrecompiledHeader.h"

#include "pcsx2/Achievements.h"
#include "pcsx2/GS.h"
#include "pcsx2/GameList.h"
#include "pcsx2/Host.h"
#include "pcsx2/ImGui/FullscreenUI.h"
#include "pcsx2/ImGui/ImGuiFullscreen.h"
#include "pcsx2/ImGui/ImGuiManager.h"
#include "pcsx2/Input/InputManager.h"
#include "pcsx2/VMManager.h"

#include <cstring>

void Host::CommitBaseSettingChanges() {}
void Host::LoadSettings(SettingsInterface&, std::unique_lock<std::mutex>&) {}
void Host::CheckForSettingsChanges(const Pcsx2Config&) {}
bool Host::RequestResetSettings(bool, bool, bool, bool, bool) { return false; }
void Host::SetDefaultUISettings(SettingsInterface&) {}
bool Host::LocaleCircleConfirm() { return false; }
std::unique_ptr<ProgressCallback> Host::CreateHostProgressCallback() { return ProgressCallback::CreateNullProgressCallback(); }
void Host::ReportInfoAsync(const std::string_view title, const std::string_view message) { INFO_LOG("{}: {}", title, message); }
void Host::OpenURL(const std::string_view) {}
bool Host::CopyTextToClipboard(const std::string_view) { return false; }
std::string Host::GetTextFromClipboard() { return {}; }
void Host::BeginTextInput() {}
void Host::EndTextInput() {}
void Host::OnInputDeviceConnected(const std::string_view, const std::string_view) {}
void Host::OnInputDeviceDisconnected(const InputBindingKey, const std::string_view) {}
void Host::SetMouseMode(bool, bool) {}
void Host::SetMouseLock(bool) {}

// There is no window: pictures leave through Host::OnPicture.
static WindowInfo noWindow() {
  WindowInfo info;
  info.type = WindowInfo::Type::Surfaceless;
  return info;
}
std::optional<WindowInfo> Host::GetTopLevelWindowInfo() { return noWindow(); }
std::optional<WindowInfo> Host::AcquireRenderWindow(bool) { return noWindow(); }
void Host::ReleaseRenderWindow() {}
void Host::BeginPresentFrame() {}
void Host::RequestResizeHostDisplay(s32, s32) {}

void Host::OnVMStarting() {}
void Host::OnVMStarted() {}
void Host::OnVMDestroyed() {}
void Host::OnVMPaused() {}
void Host::OnVMResumed() {}
void Host::OnGameChanged(const std::string&, const std::string&, const std::string&, const std::string&, u32, u32) {}
void Host::OnPerformanceMetricsUpdated() {}
void Host::OnSaveStateLoading(const std::string_view) {}
void Host::OnSaveStateLoaded(const std::string_view, bool) {}
void Host::OnSaveStateSaved(const std::string_view) {}
void Host::RefreshGameListAsync(bool) {}
void Host::CancelGameListRefresh() {}
bool Host::IsFullscreen() { return false; }
void Host::SetFullscreen(bool) {}
void Host::OnCaptureStarted(const std::string&) {}
void Host::OnCaptureStopped() {}
void Host::RequestExitApplication(bool) {}
void Host::RequestExitBigPicture() {}
void Host::OnAchievementsLoginSuccess(const char*, u32, u32, u32) {}
void Host::OnAchievementsLoginRequested(Achievements::LoginRequestReason) {}
void Host::OnAchievementsHardcoreModeChanged(bool) {}
void Host::OnAchievementsRefreshed() {}
bool Host::InBatchMode() { return true; }
bool Host::InNoGUIMode() { return true; }
bool Host::ShouldPreferHostFileSelector() { return false; }
void Host::OpenHostFileSelectorAsync(std::string_view, bool, FileSelectorCallback callback, FileSelectorFilters, std::string_view) { callback({}); }
int Host::LocaleSensitiveCompare(std::string_view left, std::string_view right) { return left.compare(right); }

std::optional<u32> InputManager::ConvertHostKeyboardStringToCode(const std::string_view) { return {}; }
std::optional<std::string> InputManager::ConvertHostKeyboardCodeToString(u32) { return {}; }
const char* InputManager::ConvertHostKeyboardCodeToIcon(u32) { return nullptr; }

BEGIN_HOTKEY_LIST(g_host_hotkeys)
END_HOTKEY_LIST()

s32 Host::Internal::GetTranslatedStringImpl(const std::string_view, const std::string_view text, char* out, size_t space) {
  if(text.size() > space) return -1;
  if(!text.empty()) std::memcpy(out, text.data(), text.size());
  return (s32)text.size();
}

std::string Host::TranslatePluralToString(const char*, const char* text, const char*, int count) {
  std::string out(text), number = std::to_string(count);
  for(size_t at = 0; (at = out.find("%n", at)) != std::string::npos; at += number.size()) out.replace(at, 2, number);
  return out;
}
