/* The PlayStation 3 test game: a blue picture that turns red while Circle is held, a tone, and what the controller says. */
typedef unsigned char u8;
typedef unsigned short u16;
typedef unsigned int u32;

int cellPadInit(u32 most);
int cellPadGetData(u32 port, void *data);
int cellPadSetActDirect(u32 port, const u8 *motors);
int cellAudioInit(void);
int cellAudioPortOpen(const void *wanted, u32 *port);
int cellAudioGetPortConfig(u32 port, void *config);
int cellAudioPortStart(u32 port);
int cellVideoOutConfigure(u32 output, const void *config, const void *option, u32 wait);
int _cellGcmInitBody(u32 **context, u32 commands, u32 size, u32 address);
void cellGcmGetConfiguration(u32 *config);
int cellGcmSetDisplayBuffer(u32 id, u32 offset, u32 pitch, u32 width, u32 height);
void cellGcmSetFlipMode(u32 mode);
int _cellGcmSetFlipCommand(u32 *context, u32 id);
volatile u32 *cellGcmGetControlRegister(void);
int cellGcmAddressToOffset(u32 address, u32 *offset);

/* 0: pictures shown, 1: buttons, 2: sticks, 3: number of the last step of the setup that went well */
extern volatile u32 facts[12];

static int system(u32 number, u32 a, u32 b, u32 c) {
  register u32 r3 __asm__("3") = a, r4 __asm__("4") = b, r5 __asm__("5") = c, r11 __asm__("11") = number;
  __asm__ volatile("sc" : "+r"(r3), "+r"(r4), "+r"(r5), "+r"(r11) : : "0", "6", "7", "8", "9", "10", "12", "ctr", "lr", "cr0", "memory");
  return r3;
}

static u32 *screen;

static void paint(u32 color) {
  for (u32 y = 0; y < 720; y++)
    for (u32 x = 0; x < 1280; x++) screen[y * 1280 + x] = x < 128 && y < 128 ? 0xFF00FF00 : color;
}

static u8 picture[16] = {2}, motors[8]; /* 720p */
static struct { u32 length; u16 values[64]; } pad;
/* Two channels, 8 blocks, each in 64 bits; and a level of 1. */
static const u32 sound[8] = {0, 2, 0, 8, 0, 0, 0x3F800000, 0};
static u32 config[8], port, memory, offset;

int main(void) {
  *(u32 *)(picture + 12) = 1280 * 4;
  if (system(348, 0x100000, 0x400, (u32)&memory)) return 1;
  facts[3] = 1;
  u32 *context;
  if (_cellGcmInitBody(&context, 0x10000, 0x100000, memory)) return 1;
  facts[3] = 2;
  if (cellVideoOutConfigure(0, picture, 0, 0)) return 1;
  cellGcmGetConfiguration(config);
  screen = (u32 *)config[0];
  paint(0xFF0000FF);
  if (cellGcmSetDisplayBuffer(0, 0, 1280 * 4, 1280, 720)) return 1;
  cellGcmSetFlipMode(1);
  volatile u32 *control = cellGcmGetControlRegister();
  facts[3] = 3;
  if (cellPadInit(7)) return 1;
  facts[3] = 4;
  if (cellAudioInit() || cellAudioPortOpen(sound, &port) || cellAudioGetPortConfig(port, config) || cellAudioPortStart(port)) return 1;
  facts[3] = 5;
  volatile u32 *readBlock = (u32 *)config[0] + 1;
  u32 *blocks = (u32 *)config[7];
  u32 shown = 0, lastBlock = 99;
  for (u32 time = 0;; time++) {
    /* A tone of 375 Hz, written a little ahead of where the console plays. */
    u32 block = *readBlock;
    if (block != lastBlock)
      for (u32 next = 1; next < 4; next++)
        for (u32 i = 0; i < 512; i++) blocks[(block + next & 7) * 512 + i] = i >> 1 & 64 ? 0x3F000000 : 0xBF000000;
    lastBlock = block;
    system(141, 1000, 0, 0);
    if (time & 15) continue;
    if (!cellPadGetData(0, &pad) && pad.length) {
      facts[1] = (pad.values[2] & 0xFF) << 8 | (pad.values[3] & 0xFF);
      facts[2] = (pad.values[6] & 0xFF) << 24 | (pad.values[7] & 0xFF) << 16 | (pad.values[4] & 0xFF) << 8 | (pad.values[5] & 0xFF);
      motors[0] = facts[1] >> 6 & 1, motors[1] = motors[0] ? 200 : 0; /* Cross */
      cellPadSetActDirect(0, motors);
      if ((facts[1] >> 5 & 1) != shown) paint((shown ^= 1) ? 0xFFFF0000 : 0xFF0000FF);
    }
    _cellGcmSetFlipCommand(context, 0);
    if (context[2] > context[0] + 0x4000) { /* back to the start of the list of commands */
      cellGcmAddressToOffset(context[0], &offset);
      *(u32 *)context[2] = 0x20000000 | offset;
      context[2] = context[0];
    }
    cellGcmAddressToOffset(context[2], &offset);
    __asm__ volatile("sync");
    control[0] = offset;
    facts[0]++;
  }
}
