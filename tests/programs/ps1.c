/* PlayStation. Every frame: counter + 1 in memory, a new blue; holding Circle turns it red. The first frame is written to the memory card.
   When the lid was opened and closed again, it reads the start of the new disc's SYSTEM.CNF into memory. */
typedef volatile unsigned short u16; typedef volatile unsigned int u32; typedef volatile unsigned char u8;
#define R8(a) (*(u8*)(0x1F800000 + (a)))
#define R16(a) (*(u16*)(0x1F800000 + (a)))
#define R32(a) (*(u32*)(0x1F800000 + (a)))
#define COUNTER (*(u32*)0x801F0010)
#define LID_OPENED (*(u32*)0x801F0020)
#define DISC ((u8*)0x801F0030) /* 32 bytes */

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

/* Which answer the disc drive has ready; 0 if none. */
static int drive_answer(void) { R8(0x1800) = 1; return R8(0x1803) & 7; }
static void drive_done(void) { R8(0x1800) = 1; R8(0x1803) = 0x1F; }

/* Sends the drive a command and returns the first byte of its answer, or -1. */
static int drive(int command, const u8* values, int count) {
  drive_done();
  R8(0x1800) = 0;
  for(int i = 0; i < count; i++) R8(0x1802) = values[i];
  R8(0x1801) = command;
  for(int i = 0; i < 20000 && !drive_answer(); i++);
  int kind = drive_answer(), answer = R8(0x1801);
  drive_done();
  return kind == 3 ? answer : -1;
}

static void watch_lid(unsigned count) {
  static const u8 place[3] = {0x00, 0x02, 0x21}, mode[1] = {0}; /* sector 21 */
  static int reading, asked;
  if(reading) {
    int kind = drive_answer();
    if(kind == 1) {
      R8(0x1800) = 0; R8(0x1803) = 0; R8(0x1803) = 0x80;
      for(int i = 0; i < 32; i++) DISC[i] = R8(0x1802);
      R8(0x1803) = 0;
      drive(0x09, 0, 0);
      reading = 0, LID_OPENED = 0;
    } else if(kind == 5) drive_done(), reading = 0;
    return;
  }
  if(count & 7) return;
  int state = drive(0x01, 0, 0);
  if(state < 0) return;
  if(!asked++) return; /* the drive says so once after every start */
  if(state & 0x10) LID_OPENED = 1;
  else if(LID_OPENED && (state & 2)) reading = drive(0x0E, mode, 1) >= 0 && drive(0x02, place, 3) >= 0 && drive(0x06, 0, 0) >= 0;
}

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

  COUNTER = 0, LID_OPENED = 0;
  for(int i = 0; i < 32; i++) DISC[i] = 0;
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
    watch_lid(count);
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
