/* A test game for the PS Vita. The screen is blue, red while cross is held, and green where a finger touches it.
   Circle plays a tone, and start ends the game. It counts its own starts in a file on the memory card.
   At 0x81100000: frames since the start, starts counted, the buttons, the four stick values, the touch on the back. */
typedef unsigned u32;
typedef unsigned short u16;
typedef unsigned char u8;

int sceDisplaySetFrameBuf(const void *, int), sceDisplayWaitVblankStart(void);
int sceCtrlPeekBufferPositive(int, void *, int), sceCtrlSetSamplingMode(int);
int sceTouchPeek(u32, void *, u32), sceTouchSetSamplingState(u32, u32);
int sceAudioOutOpenPort(int, int, int, int), sceAudioOutOutput(int, const void *);
int sceKernelAllocMemBlock(const char *, u32, u32, void *), sceKernelGetMemBlockBase(int, void **);
int sceKernelCreateThread(const char *, void *, int, u32, u32, int, void *), sceKernelStartThread(int, u32, void *), sceKernelExitProcess(int);
int sceIoOpen(const char *, int, int), sceIoRead(int, void *, u32), sceIoWrite(int, const void *, u32), sceIoClose(int);

struct Pad { u32 time[2], buttons; u8 lx, ly, rx, ry, rest[16]; };
struct Touch { u32 time[2], status, count; struct { u8 id, force; u16 x, y; u8 rest[10]; } at[8]; };
struct Frame { u32 size; void *base; u32 pitch, format, width, height; };

volatile u32 facts[5] __attribute__((section(".facts")));

static int music(u32 size, void *arguments) {
  static short samples[512];
  int port = sceAudioOutOpenPort(0, 256, 48000, 1);
  (void)size, (void)arguments;
  for (;;) {
    for (int i = 0; i < 512; i++) samples[i] = facts[2] & 0x2000 ? (i / 2 % 64 < 32 ? 8000 : -8000) : 0;
    sceAudioOutOutput(port, samples);
  }
  return 0;
}

int main(void) {
  void *memory = 0;
  sceKernelGetMemBlockBase(sceKernelAllocMemBlock("screen", 0x09408060, 0x400000, 0), &memory);
  u32 *pictures[2] = {memory, (u32 *)((u8 *)memory + 0x200000)};
  sceCtrlSetSamplingMode(1);
  sceTouchSetSamplingState(0, 1), sceTouchSetSamplingState(1, 1);
  u32 starts = 0;
  int file = sceIoOpen("ux0:data/richemu.bin", 1, 0777);
  if (file >= 0) sceIoRead(file, &starts, 4), sceIoClose(file);
  facts[1] = ++starts;
  file = sceIoOpen("ux0:data/richemu.bin", 0x602, 0777);
  if (file >= 0) sceIoWrite(file, &starts, 4), sceIoClose(file);
  sceKernelStartThread(sceKernelCreateThread("music", music, 0x10000100, 0x4000, 0, 0, 0), 0, 0);
  for (;;) {
    static struct Pad pad;
    static struct Touch front, back;
    sceCtrlPeekBufferPositive(0, &pad, 1);
    sceTouchPeek(0, &front, 1), sceTouchPeek(1, &back, 1);
    facts[2] = pad.buttons, facts[3] = pad.lx | pad.ly << 8 | pad.rx << 16 | pad.ry << 24;
    facts[4] = back.count ? back.at[0].x | back.at[0].y << 16 : 0;
    if (pad.buttons & 8) sceKernelExitProcess(0);
    u32 *to = pictures[facts[0] & 1], color = pad.buttons & 0x4000 ? 0xFF0000FF : 0xFFFF0000;
    int x = front.count ? front.at[0].x / 2 : -100, y = front.count ? front.at[0].y / 2 : -100;
    for (int row = 0; row < 544; row++)
      for (int column = 0; column < 960; column++)
        *to++ = column >= x - 16 && column < x + 16 && row >= y - 16 && row < y + 16 ? 0xFF00FF00 : color;
    struct Frame frame = {24, pictures[facts[0] & 1], 960, 0, 960, 544};
    sceDisplaySetFrameBuf(&frame, 1);
    facts[0]++;
    sceDisplayWaitVblankStart();
  }
}
