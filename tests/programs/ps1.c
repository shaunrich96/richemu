/* PlayStation. Every frame: counter + 1 in memory, a new blue; holding Circle turns it red. The first frame is written to the memory card. */
typedef volatile unsigned short u16; typedef volatile unsigned int u32; typedef volatile unsigned char u8;
#define R8(a) (*(u8*)(0x1F800000 + (a)))
#define R16(a) (*(u16*)(0x1F800000 + (a)))
#define R32(a) (*(u32*)(0x1F800000 + (a)))
#define COUNTER (*(u32*)0x801F0010)

static void wait(int n) { while(n--) __asm__ volatile("nop"); }

static int swap(int value) {
  R8(0x1040) = value;
  for(int i = 0; i < 4000 && !(R16(0x1044) & 2); i++);
  int answer = R8(0x1040);
  for(int i = 0; i < 1000 && !(R32(0x1070) & 0x80); i++);
  R16(0x104A) = 0x1013;
  R32(0x1070) = ~0x80;
  return answer;
}

static void select(void) { R16(0x104A) = 0x1003; wait(500); }
static void release(void) { R16(0x104A) = 0; wait(500); }

void main(void) {
  __asm__ volatile("mtc0 $zero, $12");
  R32(0x1074) = 0;
  R32(0x1814) = 0x00000000; R32(0x1814) = 0x08000001; R32(0x1814) = 0x06C60260; R32(0x1814) = 0x07040010;
  R32(0x1814) = 0x05000000; R32(0x1814) = 0x03000000;
  R16(0x104A) = 0x40; R16(0x1048) = 0x0D; R16(0x104E) = 0x88;

  /* One looping block of a square wave, played steadily. */
  R16(0x1DAA) = 0xC000; wait(500);
  R16(0x1D80) = 0x3FFF; R16(0x1D82) = 0x3FFF; R16(0x1DA6) = 0x1000 / 8; R16(0x1DAC) = 4;
  static const unsigned short wave[8] = {0x0600, 0x7777, 0x7777, 0x7777, 0x9999, 0x9999, 0x9999, 0x9999};
  for(int i = 0; i < 8; i++) R16(0x1DA8) = i ? wave[i] : 0x0600;
  R16(0x1DAA) = 0xC010; wait(5000);
  R16(0x1C00) = 0x3FFF; R16(0x1C02) = 0x3FFF; R16(0x1C04) = 0x1000; R16(0x1C06) = 0x1000 / 8; R16(0x1C08) = 0x000F; R16(0x1C0A) = 0; R16(0x1C0E) = 0x1000 / 8;
  R16(0x1DAA) = 0xC000; wait(500);
  R16(0x1D88) = 1;

  COUNTER = 0;
  for(;;) {
    while(!(R32(0x1070) & 1));
    R32(0x1070) = ~1;
    unsigned count = ++COUNTER;
    select();
    swap(1); swap(0x42); swap(0); swap(0);
    int buttons = swap(0);
    release();
    int red = !(buttons & 0x20);
    R32(0x1810) = 0x02000000 | (red ? 0x0000FF : 0xC00000 | (count >> 2 & 3) << 11);
    R32(0x1810) = 0; R32(0x1810) = 240 << 16 | 320;
    if(count == 20) {
      int sum = 64;
      select();
      swap(0x81); swap(0x57); swap(0); swap(0); swap(0); swap(64);
      for(int i = 0; i < 128; i++) { int value = i + 1; sum ^= value; swap(value); }
      swap(sum); swap(0); swap(0); swap(0);
      release();
    }
  }
}
