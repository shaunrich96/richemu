/* GameCube. Every frame: counter + 1 in memory, a new blue; holding A turns it red. At frame 20 a little is written to the
   memory card. The picture is filled in by the processor. */
typedef volatile unsigned short u16; typedef volatile unsigned int u32;
#define VI(a) (*(u16*)(0xCC002000 + (a)))
#define DSP(a) (*(u16*)(0xCC005000 + (a)))
#define SI(a) (*(u32*)(0xCC006400 + (a)))
#define EXI(a) (*(u32*)(0xCC006800 + (a)))
#define COUNTER (*(u32*)0xC0200010)
#define PICTURE ((u32*)0xC1000000)
#define SOUND ((u32*)0xC0300000)

/* Two stack frames that lead back to the program, as in every real game. Dolphin only applies codes when it finds them. */
__asm__(".section .start,\"ax\"; .globl _start; _start: lis 1, 0x8010; addi 3, 1, 16; lis 4, 0x8001; stw 3, 0(1); stw 4, 4(1); stw 4, 4(3); b main; .text");

/* Sends up to 4 bytes to the memory card. */
static void card(unsigned data, int bytes) {
  EXI(0x10) = data;
  EXI(0x0C) = (bytes - 1) << 4 | 1 << 2 | 1;
  while(EXI(0x0C) & 1);
}

/* The two halves of a picture follow each other; this changes with every half. */
static int half(void) { return VI(0x2C) > 263; }

void main(void) {
  /* 640x480, interlaced. */
  VI(0x02) = 0;
  VI(0x00) = 240 << 4 | 6;
  VI(0x0C) = 3; VI(0x0E) = 0x18; VI(0x10) = 2; VI(0x12) = 0x19;
  VI(0x48) = 40 << 8 | 80;
  VI(0x1C) = 0x1008; VI(0x1E) = 0; VI(0x24) = 0x1008; VI(0x26) = 1280 / 32;
  VI(0x02) = 1;

  /* Sound: a looping square wave. */
  for(int i = 0; i < 1024; i++) SOUND[i] = i & 16 ? 0x30003000 : 0xD000D000;
  DSP(0x30) = 0x0030; DSP(0x32) = 0;
  DSP(0x36) = 0x8000 | 1024 * 4 / 32;

  SI(0x00) = 0x00400300;
  SI(0x30) = 0x00F70280;
  SI(0x38) = 0x80000000;

  COUNTER = 0;
  unsigned shown = 0;
  for(int now = half();;) {
    while(half() == now);
    now = !now;
    unsigned count = COUNTER + 1;
    COUNTER = count;
    unsigned high = SI(0x04); (void)SI(0x08);
    /* Brightness and the two color values of YUV. */
    unsigned light = 41 + (count >> 2 & 3) * 40;
    unsigned color = high & 0x01000000 ? 0x515A51F0 : light << 24 | 0xF0006E | light << 8;
    if(color != shown) for(int i = 0; i < 640 * 480 / 2; i++) PICTURE[i] = color;
    shown = color;

    if(count == 20) {
      EXI(0x00) = 1 << 7 | 4 << 4;
      card(0xF2005000, 4); card(0, 1);   /* write to the first free block */
      for(int i = 0; i < 32; i++) card(0x01020304 * (i + 1), 4);
      EXI(0x00) = 0;
    }
  }
}
