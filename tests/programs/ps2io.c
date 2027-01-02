/* PlayStation 2, second processor: plays a tone, reads the disc, and tells the main processor what the controller does.
   Every message is a number (1 buttons, 2 left stick, 3 disc) and 24 bits. */
typedef volatile unsigned short u16; typedef volatile unsigned int u32; typedef volatile unsigned char u8;
#define R8(a) (*(u8*)(0xA0000000 + (a)))
#define R16(a) (*(u16*)(0xA0000000 + (a)))
#define R32(a) (*(u32*)(0xA0000000 + (a)))
#define SOUND(a) R16(0x1F900400 + (a))

static void wait(int n) { while(n--) __asm__ volatile("nop"); }

static void pad(const unsigned char* send, unsigned char* answer) {
  R32(0x1F808200) = 9 << 8 | 9 << 18;
  R32(0x1F808204) = 0;
  for(int i = 0; i < 9; i++) R8(0x1F808260) = send[i];
  R32(0x1F808268) = 0x3BD;
  R32(0x1F808280) = R32(0x1F808280);
  for(int i = 0; i < 9; i++) answer[i] = R8(0x1F808264);
}

static void tell(unsigned number, unsigned value) { R32(0x1D000010) = number << 24 | value; wait(20000); }

__attribute__((section(".start"))) void main(void) {
  static const unsigned short wave[8] = {0x0700, 0x7777, 0x7777, 0x7777, 0x9999, 0x9999, 0x9999, 0x9999};
  SOUND(0x19A) = 0xC000; wait(500);
  SOUND(0x1A8) = 0; SOUND(0x1AA) = 0x5000;
  for(int i = 0; i < 8; i++) SOUND(0x1AC) = wave[i];
  wait(5000);
  R16(0x1F900788) = 0x3FFF; R16(0x1F90078A) = 0x3FFF;
  SOUND(0x198) = 0x0FFF;
  SOUND(0x188) = 1; SOUND(0x18A) = 0; SOUND(0x190) = 1; SOUND(0x192) = 0;
  SOUND(0x00) = 0x3FFF; SOUND(0x02) = 0x3FFF; SOUND(0x04) = 0x1000; SOUND(0x06) = 0x000F; SOUND(0x08) = 0;
  SOUND(0x1C0) = 0; SOUND(0x1C2) = 0x5000;
  SOUND(0x1A0) = 1; SOUND(0x1A2) = 0;

  unsigned char answer[9];
  static const unsigned char setup[4][9] = {{1, 0x43, 0, 1}, {1, 0x44, 0, 1, 3}, {1, 0x4D, 0, 0, 1, 255, 255, 255, 255}, {1, 0x43, 0, 0}};
  for(int i = 0; i < 4; i++) pad(setup[i], answer);

  u32* sector = (u32*)0xA0010000;
  sector[0] = 0;
  int tries = 0;
  for(;;) {
    /* Holding Cross shakes the controller: a small motor that is on or off, and a large one. */
    unsigned char send[9] = {1, 0x42, 0, 0, 0, 0, 0, 0, 0};
    pad(send, answer);
    unsigned buttons = ~(answer[3] | answer[4] << 8) & 0xFFFF;
    if(buttons & 0x4000) { send[3] = 1; send[4] = 128; pad(send, answer); }
    tell(1, buttons >> 8 | (buttons & 0xFF) << 8);
    tell(2, answer[7] | answer[8] << 8);
    if(!sector[0] && (tries++ & 63) == 0 && (R8(0x1F402005) & 0xC0) == 0x40) {
      R32(0x1F8010F0) |= 0x8000;
      R32(0x1F8010B0) = 0x10000; R32(0x1F8010B4) = 1 << 16 | 512; R32(0x1F8010B8) = 0x41000200;
      static const unsigned char read[11] = {21, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0};
      for(int i = 0; i < 11; i++) R8(0x1F402005) = read[i];
      R8(0x1F402004) = 6;
    }
    tell(3, sector[0] & 0xFFFFFF);
  }
}
