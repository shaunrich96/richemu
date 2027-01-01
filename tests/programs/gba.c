/* Game Boy Advance. Every frame: counter + 1 in memory and in the battery save, a new blue; holding A turns it red. */
typedef volatile unsigned short u16; typedef volatile unsigned int u32; typedef volatile unsigned char u8;
#define R16(a) (*(u16*)(a))
#define COUNTER (*(u32*)0x03000010)
#define SAVE ((u8*)0x0E000000)
__attribute__((used, section(".id"))) const char id[] = "SRAM_V113";

void main(void) {
  R16(0x04000000) = 0;                        /* nothing but the background color */
  R16(0x04000084) = 0x80; R16(0x04000080) = 0xFF77; R16(0x04000082) = 2;
  R16(0x04000062) = 0xF080; R16(0x04000064) = 0x8700;  /* a steady tone */
  COUNTER = 0;
  for(;;) {
    while(R16(0x04000006) == 160);
    while(R16(0x04000006) != 160);
    unsigned count = ++COUNTER;
    SAVE[0] = count;
    R16(0x05000000) = R16(0x04000130) & 1 ? 0x7C00 | (count >> 2 & 3) << 8 : 0x001F;
  }
}
