/* Saturn. Runs in place of the console's BIOS, which the tests can't include. Every frame: counter + 1 in memory and in the
   battery memory, a new blue; holding A turns it red. */
typedef volatile unsigned short u16; typedef volatile unsigned int u32; typedef volatile unsigned char u8;
#define R8(a) (*(u8*)(a))
#define R16(a) (*(u16*)(a))
#define R32(a) (*(u32*)(a))
#define COUNTER R32(0x26000010)

__asm__(".text; .long 0x200, 0x06100000, 0x200, 0x06100000; .space 0x1F0; bra run; nop");

static inline __attribute__((always_inline)) void wait(int n) { while(n--) __asm__ volatile("nop"); }

static __attribute__((used)) void run(void) {
  R16(0x25F80000) = 0x8000;                   /* display on, 224 lines */
  for(int i = 2; i < 0x120; i += 2) if(i != 4 && i != 8 && i != 10) R16(0x25F80000 + i) = 0;
  /* A looping square wave. */
  R8(0x2010001F) = 0x06; wait(20000);         /* sound processor on: its memory holds zeros, so stop it again */
  R8(0x2010001F) = 0x07; wait(20000);
  for(int i = 0; i < 64; i++) R16(0x25A01000 + i * 2) = i < 32 ? 0x3000 : 0xD000;
  R16(0x25B00400) = 0x020F;
  for(int i = 0; i < 0x20; i += 2) R16(0x25B00000 + i) = 0;
  R16(0x25B00002) = 0x1000; R16(0x25B00006) = 63; R16(0x25B00008) = 0x001F; R16(0x25B0000A) = 0;
  R16(0x25B0000C) = 0; R16(0x25B00010) = 0; R16(0x25B00016) = 0xE000;
  R16(0x25B00000) = 0x1820;
  R8(0x2010007D) = 1; R8(0x20100079) = 0x60;  /* read the first pad directly */
  COUNTER = 0;
  for(;;) {
    while(R16(0x25F80004) & 8);
    while(!(R16(0x25F80004) & 8));
    unsigned count = COUNTER + 1;
    COUNTER = count;
    R8(0x20180001 + 0x7F00 * 2) = count;
    R8(0x20100075) = 0x40; wait(20);          /* B, C, A, Start */
    int red = !(R8(0x20100075) & 4);
    R16(0x25E00000) = 0x8000 | (red ? 0x001F : 0x6000 | (count >> 2 & 3) << 6);
  }
}
