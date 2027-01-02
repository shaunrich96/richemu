/* Nintendo DS, main processor. Top screen as on the other consoles. The lower screen is black, and while it is
   touched shows red = x / 8 and green = y / 8, as measured by the second processor. */
typedef volatile unsigned short u16; typedef volatile unsigned int u32; typedef volatile unsigned char u8;
#define R16(a) (*(u16*)(a))
#define R32(a) (*(u32*)(a))
#define COUNTER R32(0x02000010)
#define TOUCH ((u16*)0x027FF000)              /* pressed, x, y; written by ds7.c */

static void spi(unsigned value, int more) {
  R16(0x040001A0) = 0xA000 | (more ? 0x40 : 0);
  R16(0x040001A2) = value;
  while(R16(0x040001A0) & 0x80);
}

void main(void) {
  R32(0x04000208) = 0;
  R32(0x04000304) = 0x8203;                   /* both screens on, main one on top */
  R32(0x04000000) = 0x10000; R32(0x04001000) = 0x10000;
  R16(0x0400006C) = 0; R16(0x0400106C) = 0;
  R16(0x04000204) &= ~0x800;                  /* this processor owns the cartridge */
  COUNTER = 0;
  for(;;) {
    while(R16(0x04000006) == 192);
    while(R16(0x04000006) != 192);
    unsigned count = ++COUNTER;
    spi(6, 0);                                /* allow a write, then store the counter at address 0 */
    spi(2, 1); spi(0, 1); spi(0, 1); spi(count & 0xFF, 0);
    R16(0x040001A0) = 0;
    R16(0x05000000) = R16(0x04000130) & 1 ? 0x7C00 | (count >> 2 & 3) << 8 : 0x001F;
    R16(0x05000400) = TOUCH[0] ? TOUCH[1] >> 3 | TOUCH[2] >> 3 << 5 : 0;
  }
}
