// What PPSSPP expects of its own Android app. RichEMU gives it plain files and draws by itself, so there is no Java side.
#include "Common/System/System.h"
#include "android/jni/app-android.h"

JNIEnv *getEnv() { return nullptr; }
jclass findClass(const char *) { return nullptr; }
jobject Android_GetActivity(JNIEnv *) { return nullptr; }
std::string Android_GetInputDeviceDebugString() { return ""; }
std::vector<std::string> Android_GetNativeCrashHistory(int) { return {}; }

bool System_AudioRecordingIsAvailable() { return false; }
