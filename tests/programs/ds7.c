/* Nintendo DS, second processor: reads the touchscreen and plays a tone. */
typedef volatile unsigned short u16; typedef volatile unsigned int u32;
#define R16(a) (*(u16*)(a))
#define R32(a) (*(u32*)(a))
#define TOUCH ((u16*)0x027FF000)

static unsigned spi(unsigned value, int more) {
  R16(0x040001C0) = 0x8201 | (more ? 0x800 : 0);
  R16(0x040001C2) = value;
  while(R16(0x040001C0) & 0x80);
  return R16(0x040001C2) & 0xFF;
}

static unsigned measure(unsigned channel) {
  spi(0x80 | channel << 4, 1);
  unsigned high = spi(0, 1), low = spi(0, 0);
  return ((high & 0x7F) << 5 | low >> 3) >> 4; /* this emulated screen is calibrated to 16 units per dot */
}

void main(void) {
  R32(0x04000208) = 0;
  R32(0x04000304) = 1; R16(0x04000504) = 0x200; R16(0x04000500) = 0x807F;
  R16(0x04000488) = 0xF000; R32(0x04000480) = 0xE340007F;  /* square wave on channel 8 */
  for(;;) {
    while(R16(0x04000006) == 180);
    while(R16(0x04000006) != 180);
    int pressed = !(R16(0x04000136) & 0x40);
    if(pressed) { TOUCH[1] = measure(5); TOUCH[2] = measure(1); }
    TOUCH[0] = pressed;
  }
}
