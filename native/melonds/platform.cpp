// What melonDS expects its application to provide. Games get no network, camera or add-ons.
#ifdef __ANDROID__
#include <dlfcn.h>
#endif
#include "Platform.h"

#include <chrono>
#include <condition_variable>
#include <cstdarg>
#include <cstdio>
#include <cstdlib>
#include <mutex>
#include <thread>

extern bool blowing;
void dsStopped();

namespace melonDS::Platform {

void SignalStop(StopReason, void*) { dsStopped(); }

// Saves go through rich_get_save, and nothing else the DS has needs a file.
std::string GetLocalFilePath(const std::string& name) { return name; }
FileHandle* OpenFile(const std::string&, FileMode) { return nullptr; }
FileHandle* OpenLocalFile(const std::string&, FileMode) { return nullptr; }
bool FileExists(const std::string&) { return false; }
bool LocalFileExists(const std::string&) { return false; }
bool CheckFileWritable(const std::string&) { return false; }
bool CheckLocalFileWritable(const std::string&) { return false; }
bool CloseFile(FileHandle*) { return false; }
bool IsEndOfFile(FileHandle*) { return true; }
bool FileReadLine(char*, int, FileHandle*) { return false; }
u64 FilePosition(FileHandle*) { return 0; }
bool FileSeek(FileHandle*, s64, FileSeekOrigin) { return false; }
void FileRewind(FileHandle*) {}
u64 FileRead(void*, u64, u64, FileHandle*) { return 0; }
bool FileFlush(FileHandle*) { return false; }
u64 FileWrite(const void*, u64, u64, FileHandle*) { return 0; }
u64 FileWriteFormatted(FileHandle*, const char*, ...) { return 0; }
u64 FileLength(FileHandle*) { return 0; }

void Log(LogLevel, const char* format, ...) {
  if(!getenv("RICHEMU_LOG")) return;
  va_list arguments;
  va_start(arguments, format);
  vfprintf(stderr, format, arguments);
  va_end(arguments);
}

struct Thread { std::thread thread; };
Thread* Thread_Create(std::function<void()> work) { return new Thread{std::thread(std::move(work))}; }
void Thread_Wait(Thread* thread) { if(thread->thread.joinable()) thread->thread.join(); }
void Thread_Free(Thread* thread) { Thread_Wait(thread); delete thread; }

struct Semaphore {
  std::mutex lock;
  std::condition_variable changed;
  int count = 0;
};
Semaphore* Semaphore_Create() { return new Semaphore; }
void Semaphore_Free(Semaphore* semaphore) { delete semaphore; }
void Semaphore_Reset(Semaphore* semaphore) { std::lock_guard guard(semaphore->lock); semaphore->count = 0; }
void Semaphore_Wait(Semaphore* semaphore) {
  std::unique_lock guard(semaphore->lock);
  semaphore->changed.wait(guard, [&] { return semaphore->count > 0; });
  semaphore->count--;
}
bool Semaphore_TryWait(Semaphore* semaphore, int milliseconds) {
  std::unique_lock guard(semaphore->lock);
  if(!semaphore->changed.wait_for(guard, std::chrono::milliseconds(milliseconds), [&] { return semaphore->count > 0; })) return false;
  semaphore->count--;
  return true;
}
void Semaphore_Post(Semaphore* semaphore, int count) {
  { std::lock_guard guard(semaphore->lock); semaphore->count += count; }
  semaphore->changed.notify_all();
}

struct Mutex { std::mutex mutex; };
Mutex* Mutex_Create() { return new Mutex; }
void Mutex_Free(Mutex* mutex) { delete mutex; }
void Mutex_Lock(Mutex* mutex) { mutex->mutex.lock(); }
void Mutex_Unlock(Mutex* mutex) { mutex->mutex.unlock(); }
bool Mutex_TryLock(Mutex* mutex) { return mutex->mutex.try_lock(); }

void Sleep(u64 microseconds) { std::this_thread::sleep_for(std::chrono::microseconds(microseconds)); }
u64 GetUSCount() { return std::chrono::duration_cast<std::chrono::microseconds>(std::chrono::steady_clock::now().time_since_epoch()).count(); }
u64 GetMSCount() { return GetUSCount() / 1000; }

void WriteNDSSave(const u8*, u32, u32, u32, void*) {}
void WriteGBASave(const u8*, u32, u32, u32, void*) {}
void WriteFirmware(const Firmware&, u32, u32, void*) {}
void WriteDateTime(int, int, int, int, int, int, void*) {}

void MP_Begin(void*) {}
void MP_End(void*) {}
int MP_SendPacket(u8*, int, u64, void*) { return 0; }
int MP_RecvPacket(u8*, u64*, void*) { return 0; }
int MP_SendCmd(u8*, int, u64, void*) { return 0; }
int MP_SendReply(u8*, int, u64, u16, void*) { return 0; }
int MP_SendAck(u8*, int, u64, void*) { return 0; }
int MP_RecvHostPacket(u8*, u64*, void*) { return 0; }
u16 MP_RecvReplies(u8*, u64, u16, void*) { return 0; }
int Net_SendPacket(u8*, int, void*) { return 0; }
int Net_RecvPacket(u8*, void*) { return 0; }

void Camera_Start(int, void*) {}
void Camera_Stop(int, void*) {}
void Camera_CaptureFrame(int, u32*, int, int, bool, void*) {}

void Mic_Start(void*) {}
void Mic_Stop(void*) {}
int Mic_ReadInput(s16* samples, int count, void*) {
  // Breath sounds like noise, which is all that games which ask you to blow listen for.
  static u32 noise = 1;
  for(int i = 0; i < count; i++) {
    noise = noise * 1664525 + 1013904223;
    samples[i] = blowing ? (s16)(noise >> 16) : 0;
  }
  return count;
}

AACDecoder* AAC_Init() { return nullptr; }
void AAC_DeInit(AACDecoder*) {}
bool AAC_Configure(AACDecoder*, int, int) { return false; }
bool AAC_DecodeFrame(AACDecoder*, const void*, int, void*, int) { return false; }

bool Addon_KeyDown(KeyType, void*) { return false; }
void Addon_RumbleStart(u32, void*) {}
void Addon_RumbleStop(void*) {}
float Addon_MotionQuery(MotionQueryType, void*) { return 0; }

#ifdef __ANDROID__
// melonDS gets the console's memory from Android's own library.
DynamicLibrary* DynamicLibrary_Load(const char* name) { return (DynamicLibrary*)dlopen(name, RTLD_NOW); }
void DynamicLibrary_Unload(DynamicLibrary* library) { dlclose(library); }
void* DynamicLibrary_LoadFunction(DynamicLibrary* library, const char* name) { return library ? dlsym(library, name) : nullptr; }
#else
DynamicLibrary* DynamicLibrary_Load(const char*) { return nullptr; }
void DynamicLibrary_Unload(DynamicLibrary*) {}
void* DynamicLibrary_LoadFunction(DynamicLibrary*, const char*) { return nullptr; }
#endif

}
