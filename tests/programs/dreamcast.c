/* Dreamcast. Every frame: counter + 1 in memory, a new blue; holding A turns it red. At frame 20 a little is written to the
   memory card. The picture is one rectangle, drawn by the 3D chip. */
typedef volatile unsigned short u16; typedef volatile unsigned int u32;
#define R16(a) (*(u16*)(a))
#define R32(a) (*(u32*)(a))
#define VRAM(a) R32(0xA5000000 + (a))
#define PVR(a) R32(0xA05F8000 + (a))
#define COUNTER R32(0xAC200010)
#define SEND ((u32*)0xAC300000)
#define REPLY ((u32*)0xAC301000)

__asm__(".section .start; .globl _start; _start: mov.l 1f, r15; mov.l 2f, r0; jmp @r0; nop; .align 2; 1: .long 0x8C800000; 2: .long main; .text");

/* Asks a device on port A something and waits for its answer. */
static void maple(unsigned command, unsigned device, const unsigned* data, int count) {
  SEND[0] = 0x80000000 | count;
  SEND[1] = 0x0C301000;
  SEND[2] = command | device << 8 | count << 24;
  for(int i = 0; i < count; i++) SEND[3 + i] = data[i];
  R32(0xA05F6C04) = 0x0C300000;
  R32(0xA05F6C18) = 1;
  for(int i = 0; i < 200000 && R32(0xA05F6C18) & 1; i++);
}

/* One 32-byte packet for the 3D chip. */
static void packet(const unsigned* data) {
  unsigned* queue = (unsigned*)0xE0000000;
  for(int i = 0; i < 8; i++) queue[i] = data[i];
  __asm__ volatile("pref @%0" : : "r"(queue) : "memory");
}

void main(void) {
  R32(0xFF000038) = 0x10; R32(0xFF00003C) = 0x10;   /* where the store queues lead: the 3D chip */

  /* 640x480, interlaced, 16-bit color. */
  PVR(0x08) = 0;
  PVR(0xD8) = 524 << 16 | 857; PVR(0xD0) = 0x150; PVR(0xDC) = 0x24 << 16 | 0x204; PVR(0xD4) = 0x7E << 16 | 0x345;
  PVR(0xE0) = 0x07D6C63F; PVR(0xCC) = 0x150104; PVR(0xC8) = 0x03450000; PVR(0xEC) = 0xA4; PVR(0xF0) = 0x120012;
  PVR(0x44) = 0x5; PVR(0x48) = 0x1; PVR(0x4C) = 160;
  PVR(0x50) = 0x200000; PVR(0x54) = 0x200000 + 1280; PVR(0x5C) = 321 << 20 | 239 << 10 | 319;
  PVR(0x60) = 0x200000; PVR(0x64) = 0x200000 + 1280; PVR(0x68) = 639 << 16; PVR(0x6C) = 479 << 16;
  PVR(0xE8) = 0x160000; PVR(0xF4) = 0x400; PVR(0x7C) = 0x0027DF77;
  for(int i = 0; i < 16; i++) VRAM(0xE0000 + i * 4) = 0;  /* the background: nothing */

  /* Sound: a looping square wave. */
  R32(0xA0702C00) |= 1;
  for(int i = 0; i < 32; i++) { while(R32(0xA05F688C) & 0x11); R32(0xA0801000 + i * 4) = i < 16 ? 0x30003000 : 0xD000D000; }
  static const unsigned channel[] = {0x0200, 0x1000, 0, 64, 0x001F, 0x001F, 0, 0, 0, 0x0F00, 0x0024, 0x1FFF, 0x1FFF, 0x1FFF, 0x1FFF, 0x1FFF};
  for(int i = 0; i < 16; i++) { while(R32(0xA05F688C) & 0x11); R32(0xA0700000 + i * 4) = channel[i]; }
  R32(0xA0702800) = 0x000F;
  R32(0xA0700000) = 0xC200;

  /* The 3D chip's lists: one screen of tiles, all pointing to the same list. */
  for(int y = 0; y < 15; y++) for(int x = 0; x < 20; x++) {
    u32* tile = &VRAM(0x180000 + (y * 20 + x) * 24);
    tile[0] = (x == 19 && y == 14 ? 0x80000000 : 0) | y << 8 | x << 2;
    tile[1] = 0x100000 + (y * 20 + x) * 32;
    tile[2] = tile[3] = tile[4] = tile[5] = 0x80000000;
  }

  COUNTER = 0;
  R32(0xA05F6C10) = 0; R32(0xA05F6C80) = 0xC3500000; R32(0xA05F6C8C) = 0x6155407F; R32(0xA05F6C14) = 1;
  for(;;) {
    while(PVR(0x10C) & 0x3FF);
    while(!(PVR(0x10C) & 0x3FF));
    unsigned count = COUNTER + 1;
    COUNTER = count;
    const unsigned controller = 0x01000000;
    maple(9, 0x20, &controller, 1);
    int red = (REPLY[0] & 0xFF) == 8 && !(REPLY[2] & 4);
    unsigned color = 0xFF000000 | (red ? 0xFF0000 : 0xC0 | (count >> 2 & 3) << 13);

    PVR(0x128) = 0; PVR(0x130) = 0xD0000; PVR(0x124) = 0x100000; PVR(0x12C) = 0x170000;
    PVR(0x13C) = 14 << 16 | 19; PVR(0x140) = 1;
    PVR(0x144) = 0x80000000; (void)PVR(0x144);
    static const unsigned shape[8] = {0x80000000, 0xE0000000, 0x20800000};
    packet(shape);
    for(int i = 0; i < 4; i++) {
      /* 640, 480 and 1 as floating point numbers. */
      const unsigned corner[8] = {i == 3 ? 0xF0000000 : 0xE0000000, i & 1 ? 0x44200000 : 0, i & 2 ? 0 : 0x43F00000, 0x3F800000, 0, 0, color, 0};
      packet(corner);
    }
    static const unsigned end[8] = {0};
    packet(end);
    PVR(0x20) = 0; PVR(0x2C) = 0x180000; PVR(0x88) = 0x38D1B717; PVR(0x8C) = 0x01000000 | 0xE0000 / 4 << 3;
    PVR(0x14) = 0xFFFFFFFF;

    if(count == 20) {
      unsigned block[34];
      block[0] = 0x02000000; block[1] = 100 << 24;
      for(int i = 2; i < 34; i++) block[i] = 0x01020304 * i;
      maple(12, 0x01, block, 34);
    }
  }
}
