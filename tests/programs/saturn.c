/* Saturn. Every frame: counter + 1 in memory and in the battery memory, a new blue; holding A turns it red.
   Built twice: as a game that RichEMU's own BIOS starts, which first checks that BIOS's calls, and (with BIOS defined) to run
   in place of a BIOS that a person supplies. */
typedef volatile unsigned short u16; typedef volatile unsigned int u32; typedef volatile unsigned char u8;
#define R8(a) (*(u8*)(a))
#define R16(a) (*(u16*)(a))
#define R32(a) (*(u32*)(a))
#ifdef BIOS
#define COUNTER R32(0x26000010)
#else
#define COUNTER R32(0x26050010)
#endif
#define RESULT R32(0x26050020)

#ifdef BIOS
__asm__(".section .start,\"ax\"; .long 0x200, 0x06100000, 0x200, 0x06100000; .space 0x1F0; mov.l 1f, r0; jmp @r0; nop; .align 2; 1: .long run; .text");
#else
__asm__(".section .start,\"ax\"; mov.l 1f, r0; jmp @r0; nop; .align 2; 1: .long run; .text");

#define CALL(place, ...) ((int (*)())R32(place))(__VA_ARGS__)
#define VBLANKS R32(0x26050030)
#define SLAVE R32(0x26050034)
struct Entry { char name[12], comment[11]; u8 language; unsigned date, size; u16 blocks; };
static void onVblank(void) { VBLANKS++; }
static void second(void) { for(;;) SLAVE++; }
static int same(const char* a, const char* b, int size) { while(size--) if(*a++ != *b++) return 0; return 1; }
static void setStatus(unsigned value) { __asm__ volatile("ldc %0, sr" : : "r"(value) : "memory"); }

/* Returns 0, or the number of the first check that failed. */
static int check(void) {
  #define CHECK(n, condition) RESULT = n; if(!(condition)) return n
  unsigned* work = (unsigned*)0x06020000;
  u16* devices = (u16*)0x06030000;
  char* data = (char*)0x06031000;
  char* back = (char*)0x06038000;
  struct Entry* entry = (struct Entry*)0x06030100;
  struct Entry* list = (struct Entry*)0x06030200;

  CALL(0x06000358, 0x06018000, work, devices);                          /* saved games */
  CHECK(1, devices[0] == 1 && devices[1] == 1 && devices[2] == 0);
  #define BACKUP(n) ((int (*)())((unsigned*)R32(0x06000354))[n])
  CHECK(2, BACKUP(1)(0, 0) == 0 && BACKUP(1)(1, 0) == 1);
  unsigned stats[6];
  CHECK(3, BACKUP(3)(0, 100, stats) == 0 && stats[0] == 0x8000 && stats[1] == 512 && stats[2] == 64);
  unsigned left = stats[4];
  CHECK(4, left <= 510 && left > 400);
  for(int i = 0; i < 12; i++) entry->name[i] = "RICHEMU_ONE"[i];
  for(int i = 0; i < 11; i++) entry->comment[i] = "a comment."[i];
  for(unsigned i = 0; i < 6000; i++) data[i] = i * 7 + (i >> 8);
  static const u8 day[6] = {44, 2, 29, 13, 37, 4};                       /* it was a Thursday */
  u8 dayAgain[6];
  entry->language = 1, entry->date = BACKUP(10)(day), entry->size = 6000;
  CHECK(5, entry->date == ((44 * 365 + 11 + 31 + 28) * 24 + 13) * 60 + 37);
  BACKUP(9)(entry->date, dayAgain);
  CHECK(6, same((char*)day, (char*)dayAgain, 6));
  CHECK(7, BACKUP(4)(0, entry, data, 1) == 0);
  CHECK(8, BACKUP(4)(0, entry, data, 1) == 6);                           /* not over the old one */
  data[5999]++;
  CHECK(9, BACKUP(8)(0, entry, data) == 7);
  CHECK(10, BACKUP(4)(0, entry, data, 0) == 0 && BACKUP(8)(0, entry, data) == 0);
  CHECK(11, BACKUP(5)(0, entry, back) == 0 && same(data, back, 6000));
  entry->name[8] = 'T', entry->size = 1;
  CHECK(12, BACKUP(5)(0, entry, back) == 5);
  CHECK(13, BACKUP(4)(0, entry, data, 1) == 0);
  CHECK(14, BACKUP(7)(0, "RICHEMU", 1, list) == -2 && BACKUP(7)(0, "RICHEMU", 9, list) == 2);
  CHECK(15, same(list[0].name, "RICHEMU_ONE", 12) && list[0].size == 6000 && list[0].blocks == 104 && same(list[1].comment, "a comment.", 11) && list[1].size == 1);
  CHECK(16, BACKUP(3)(0, 100, stats) == 0 && stats[4] == left - 105);
  CHECK(17, BACKUP(6)(0, "RICHEMU_ONE") == 0 && BACKUP(6)(0, "RICHEMU_ONE") == 5 && BACKUP(7)(0, "RICHEMU", 9, list) == 1);
  entry->size = 32000;
  CHECK(18, BACKUP(4)(0, entry, data, 0) == 4);

  CHECK(20, CALL(0x06000330, 3) == 1 && CALL(0x06000330, 3) == 0);       /* semaphores */
  CALL(0x06000334, 3);
  CHECK(21, CALL(0x06000330, 3) == 1);

  CALL(0x06000320, 1);                                                   /* the other clock speed */
  CHECK(22, R32(0x06000324) == 1);
  CALL(0x06000320, 0);                                                   /* and back, as this picture needs */
  CHECK(23, R32(0x06000324) == 0);

  VBLANKS = 0;                                                           /* interrupts */
  CALL(0x06000300, 0x40, onVblank);
  CHECK(27, CALL(0x06000304, 0x40) == (int)onVblank);
  CALL(0x06000344, ~1, 0);
  R16(0x25F80000) = 0x8000;
  setStatus(0);
  for(int i = 0; i < 2000000 && VBLANKS < 3; i++) __asm__ volatile("nop");
  CHECK(24, VBLANKS == 3 && R32(0x06000348) == 0xFFFFFFFE);

  SLAVE = 0;                                                             /* the second CPU */
  CALL(0x06000310, 0x94, second);
  while(R8(0x20100063) & 1);
  R8(0x20100063) = 1, R8(0x2010001F) = 2;
  for(int i = 0; i < 200000 && SLAVE < 100; i++) __asm__ volatile("nop");
  CHECK(25, SLAVE >= 100);
  R8(0x2010001F) = 3;
  CALL(0x06000310, 0x94, 0);
  CHECK(26, R32(0x06000250) != (unsigned)second);
  return 0;
}
#endif

static inline __attribute__((always_inline)) void wait(int n) { while(n--) __asm__ volatile("nop"); }

__attribute__((used)) void run(void) {
#ifndef BIOS
  RESULT = 1000 + check();
#endif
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
