/* A replacement for the Saturn's BIOS, for people who don't have a file of their own. It starts the game on the disc and
   answers the calls that games make to the BIOS. It has no menus, CD player or start-up animation, and holds nothing of Sega's.

   How each call behaves was worked out from Yabause's emulated BIOS (yabause/src/bios.c and yabause.c, (C) 2006 Theo Berkau
   and others, GPL 2.0 or later), so this file is GPL 2.0 or later too. build.py turns it into bios.inc. */
typedef unsigned char u8; typedef unsigned short u16; typedef unsigned int u32; typedef signed char s8;
#define R8(a) (*(volatile u8*)(a))
#define R16(a) (*(volatile u16*)(a))
#define R32(a) (*(volatile u32*)(a))
#define USED __attribute__((used))

/* The system area at the start of high memory. Games know these places. */
#define SYSTEM 0x06000000
#define SLAVE_VECTORS 0x06000400
#define SLAVE_STACK 0x060002AC
#define CLOCK 0x06000324
#define MASK 0x06000348         /* what was last written to the SCU's interrupt mask */
#define BACKUP 0x06000354
#define HANDLERS 0x06000A00     /* of the SCU's 32 interrupts */
#define PRIORITIES 0x06000A80   /* for each, the CPU's interrupt level << 16 | the SCU's mask */
#define SEMAPHORES 0x26000B00

#define SCU 0x25FE0000
#define VDP2 0x25F80000
#define SMPC_COMMAND R8(0x2010001F)
#define SMPC_BUSY R8(0x20100063)

__asm__(
  ".section .start,\"ax\"\n"
  "  .long _start, 0x06002000, _start, 0x06002000\n"
  "  .space 0x1F0\n"
  "_start:\n"                          /* both CPUs begin here */
  "  mov.l 1f, r0\n  mov.l @r0, r0\n"  /* the top bit of BCR1's low half says which one this is */
  "  extu.w r0, r0\n  shlr8 r0\n  tst #0x80, r0\n"
  "  bt 2f\n"
  "  mov.l 3f, r0\n  jmp @r0\n  nop\n"
  "2: mov.l 4f, r0\n  jmp @r0\n  nop\n"
  "  .align 2\n1: .long 0xFFFFFFE0\n3: .long slave\n4: .long master\n"

  /* Interrupts from the SCU. r0 tells which. */
  "  .align 2\n"
  "scu_entries:\n"
  "  .set i, 0\n  .rept 32\n  mov.l r0, @-r15\n  bra scu_interrupt\n  mov #i, r0\n  nop\n  .set i, i + 1\n  .endr\n"
  "scu_interrupt:\n"
  "  mov.l r1, @-r15\n  mov.l r2, @-r15\n  mov.l r3, @-r15\n"
  "  mov.l 5f, r2\n  mov.l @r2, r1\n  mov.l r1, @-r15\n"
  "  mov.l r4, @-r15\n  mov.l r5, @-r15\n  mov.l r6, @-r15\n  mov.l r7, @-r15\n"
  "  sts.l pr, @-r15\n  stc.l gbr, @-r15\n  sts.l mach, @-r15\n  sts.l macl, @-r15\n"
  "  shll2 r0\n  mov.l 6f, r3\n  mov.l @(r0, r3), r3\n  exts.w r3, r4\n  or r4, r1\n  mov.l r1, @r2\n"
  "  mov.l 7f, r2\n  mov.l r1, @r2\n"
  "  mov.l 8f, r1\n  mov.l @(r0, r1), r1\n"
  "  swap.w r3, r3\n  extu.w r3, r3\n  ldc r3, sr\n"
  "  jsr @r1\n  nop\n"
  "  mov #-16, r0\n  extu.b r0, r0\n  ldc r0, sr\n"
  "  lds.l @r15+, macl\n  lds.l @r15+, mach\n  ldc.l @r15+, gbr\n  lds.l @r15+, pr\n"
  "  mov.l @r15+, r7\n  mov.l @r15+, r6\n  mov.l @r15+, r5\n  mov.l @r15+, r4\n"
  "  mov.l @r15+, r1\n  mov.l 5f, r2\n  mov.l r1, @r2\n  mov.l 7f, r2\n  mov.l r1, @r2\n"
  "  mov.l @r15+, r3\n  mov.l @r15+, r2\n  mov.l @r15+, r1\n  mov.l @r15+, r0\n  rte\n  nop\n"
  "  .align 2\n5: .long 0x06000348\n6: .long 0x06000A80\n7: .long 0x25FE00A0\n8: .long 0x06000A00\n"

  "ignore:\n  rte\n  nop\n"
  "stop:\n  mov #-16, r0\n  extu.b r0, r0\n  ldc r0, sr\n9: bra 9b\n  nop\n"
  "nothing:\n  rts\n  mov #0, r0\n"
  "slave_waits:\n  sleep\n  bra slave_waits\n  nop\n"

  /* jump(address, stack) as the first thing the CPU ever did */
  "jump:\n  mov r5, r15\n  mov #0, r0\n  ldc r0, gbr\n  lds r0, pr\n  lds r0, mach\n  lds r0, macl\n"
  "  mov r0, r1\n  mov r0, r2\n  mov r0, r3\n  mov r0, r5\n  mov r0, r6\n  mov r0, r7\n  mov r0, r8\n  mov r0, r9\n"
  "  mov r0, r10\n  mov r0, r11\n  mov r0, r12\n  mov r0, r13\n  mov r0, r14\n"
  "  ldc r0, sr\n  jmp @r4\n  mov r0, r4\n"
  ".text\n");

extern void scu_entries(void), ignore(void), stop(void), nothing(void), slave_waits(void), _start(void);
extern void jump(u32 address, u32 stack) __attribute__((noreturn));

static inline u32 vectorBase(void) { u32 value; __asm__("stc vbr, %0" : "=r"(value)); return value; }
static inline void setVectorBase(u32 value) { __asm__ volatile("ldc %0, vbr" : : "r"(value)); }
static inline u32 status(void) { u32 value; __asm__ volatile("stc sr, %0" : "=r"(value)); return value; }
static inline void setStatus(u32 value) { __asm__ volatile("ldc %0, sr" : : "r"(value) : "memory"); }

/* This CPU has no instruction for this. */
static u32 divide(u32 value, u32 by, u32* rest) {
  u32 result = 0, left = 0;
  for(int i = 0; i < 32; i++) {
    left = left << 1 | value >> 31, value <<= 1, result <<= 1;
    if(left >= by) left -= by, result |= 1;
  }
  if(rest) *rest = left;
  return result;
}

/* ---- Interrupts */

static const u32 priorities[32] = {
  0xF0FFFF, 0xE0FFFE, 0xD0FFFC, 0xC0FFF8, 0xB0FFF0, 0xA0FFE0, 0x90FFC0, 0x80FF80, 0x80FF80, 0x70FE00, 0x70FE00, 0x70FE00, 0x70FE00, 0x70FE00, 0x70FE00, 0x70FE00,
  0x70FE00, 0x70FE00, 0x70FE00, 0x70FE00, 0x70FE00, 0x70FE00, 0x70FE00, 0x70FE00, 0x70FE00, 0x70FE00, 0x70FE00, 0x70FE00, 0x70FE00, 0x70FE00, 0x70FE00, 0x70FE00};

/* What the system area holds at first, for each of its first 0x200 numbers: vectors, and our functions between them. */
static u32 original(u32 index);

static void setScuInterrupt(u32 vector, u32 handler) { R32(HANDLERS - 0x100 + vector * 4) = handler ? handler : (u32)nothing; }
static u32 getScuInterrupt(u32 vector) { return R32(HANDLERS - 0x100 + vector * 4); }
static void setInterrupt(u32 vector, u32 handler) {
  u32 place = vectorBase() + vector * 4;
  R32(place) = handler ? handler : place - SYSTEM < 0x800 ? original((place - SYSTEM) >> 2) : (u32)ignore;
}
static u32 getInterrupt(u32 vector) { return R32(vectorBase() + vector * 4); }

static int isSlave(void) { return R32(0xFFFFFFE0) >> 15 & 1; }
static void setMask(u32 mask) {
  if(!isSlave()) R32(MASK) = mask, R32(SCU + 0xA0) = mask;
  if(!(mask & 0x8000)) R32(SCU + 0xA8) = 1;
}
static void changeMask(u32 keep, u32 add) {
  u32 mask = (R32(MASK) & keep) | add;
  if(!isSlave()) {
    R32(MASK) = mask, R32(SCU + 0xA0) = mask;
    R32(SCU + 0xA4) = (u32)(int)(short)keep;
  }
  if(!(keep & 0x8000)) R32(SCU + 0xA8) = 1;
}
static void setPriorities(const u32* table) { for(int i = 0; i < 32; i++) R32(PRIORITIES + i * 4) = table[i]; }

/* ---- The system */

static int takeSemaphore(u32 number) {
  int taken;
  __asm__ volatile("tas.b @%1\n  movt %0" : "=r"(taken) : "r"(SEMAPHORES + number) : "t", "memory");
  return taken;
}
static void clearSemaphore(u32 number) { R8(SEMAPHORES + number) = 0; }

static void smpc(u8 command) {
  while(SMPC_BUSY & 1);
  SMPC_BUSY = 1;
  SMPC_COMMAND = command;
}

static void resetScu(void) {
  for(int level = 0; level < 3; level++) {
    u32 at = SCU + level * 0x20;
    R32(at) = 0, R32(at + 4) = 0, R32(at + 8) = 0, R32(at + 12) = 0x101, R32(at + 16) = 0, R32(at + 20) = 7;
  }
  R32(SCU + 0x60) = 0;
  R32(SCU + 0x80) = 0;
  R32(SCU + 0xB0) = 0x1FF01FF0, R32(SCU + 0xB4) = 0x1FF01FF0, R32(SCU + 0xB8) = 0x1F;
  R32(SCU + 0xC4) = 1;
  R32(SCU + 0x90) = 0x3FF, R32(SCU + 0x94) = 0x1FF, R32(SCU + 0x98) = 0;
}

static void resetPicture(void) {
  static const u16 set[][2] = {{0x10, 0x0F44}, {0x12, 0xFFFF}, {0x14, 0xFFFF}, {0x16, 0xFFFF}, {0x18, 0xFFFF}, {0x1A, 0xFFFF}, {0x1C, 0xFFFF}, {0x1E, 0xFFFF},
    {0x20, 1}, {0x30, 0x8000}, {0x40, 0x0303}, {0x42, 0x0303}, {0x78, 1}, {0x7C, 1}, {0x88, 1}, {0x8C, 1}, {0xAC, 0x4000}, {0xE0, 0x20}, {0xF8, 7},
    {0x110, 1}, {0x114, 0x200}, {0x116, 0x200}, {0x118, 0x200}, {0, 0x8000}};
  for(u32 at = 0; at < 0x120; at += 2) if(at != 4 && at != 8 && at != 10) R16(VDP2 + at) = 0;
  for(u32 i = 0; i < sizeof(set) / sizeof(*set); i++) R16(VDP2 + set[i][0]) = set[i][1];
}

/* Halves or restores the width of the picture's fine modes. The console resets most of itself and wakes us with an NMI. */
static void changeClock(u32 speed) {
  u32 before = status(), vector = vectorBase() + 11 * 4, handler = R32(vector);
  setStatus(0xF0);
  R32(CLOCK) = speed;
  R32(vector) = (u32)ignore;
  smpc(speed ? 0x0E : 0x0F);
  __asm__ volatile("sleep\n  nop");
  while(SMPC_BUSY & 1);
  R32(vector) = handler;
  resetScu();
  resetPicture();
  u32 mask = R32(MASK);
  R32(SCU + 0xA0) = mask;
  if(!(mask & 0x8000)) R32(SCU + 0xA8) = 1;
  setStatus(before);
}

/* ---- The disc */

#define CD_INTERRUPT R16(0x25890008)
#define ANSWER(n) R16(0x06000C00 + (n) * 2)

/* Sends a command and keeps the answer. Returns 0 if it was refused. */
static int cd(u16 a, u16 b, u16 c, u16 d) {
  CD_INTERRUPT = 0xFFFE;
  R16(0x25890018) = a, R16(0x2589001C) = b, R16(0x25890020) = c, R16(0x25890024) = d;
  for(u32 i = 0; i < 0x80000; i++) if(CD_INTERRUPT & 1) {
    ANSWER(0) = R16(0x25890018), ANSWER(1) = R16(0x2589001C), ANSWER(2) = R16(0x25890020), ANSWER(3) = R16(0x25890024);
    return ANSWER(0) >> 8 != 0xFF;
  }
  return 0;
}

static int startDisc(void) {
  cd(0x0401, 0, 0, 0x040F);
  for(;;) {  /* wait for the drive to settle */
    if(!cd(0x0000, 0, 0, 0)) continue;
    volatile u32 state = ANSWER(0) >> 8 & 0x0F;
    if(state >= 1 && state <= 5) break;
  }
  CD_INTERRUPT = (u16)~0x200;
  cd(0xE000, 0, 0, 0);
  while(!(CD_INTERRUPT & 0x200));
  do cd(0xE100, 0, 0, 0); while(!ANSWER(1));
  cd(0x6000, 0, 0, 0);          /* 2048 bytes a sector */
  cd(0x48FC, 0, 0, 0);
  return ANSWER(1) == 4;
}

static void stopDisc(void) {
  cd(0x11FF, 0xFFFF, 0, 0);
  cd(0x3000, 0, 0xFF00, 0);
  cd(0x48FC, 0, 0, 0);
}

static void readDisc(u32 sector, u32 count, u32 to) {
  sector += 150;
  cd(0x48FC, 0, 0, 0);
  cd(0x3000, 0, 0, 0);
  cd(0x1080 | sector >> 16, sector, 0x0080 | count >> 16, count);
  while(count) {
    cd(0x5100, 0, 0, 0);
    if(!ANSWER(3)) continue;
    CD_INTERRUPT = (u16)~2;
    if(!cd(0x6300, 0, 0, 1) || ANSWER(0) & 0x8000) continue;
    while(!(CD_INTERRUPT & 2));
    for(int i = 0; i < 512; i++, to += 4) R32(to) = R32(0x25818000);
    cd(0x0600, 0, 0, 0);
    count--;
  }
}

/* ---- Saved games. Memory for them is 8 bits wide, in the odd addresses. It is divided into blocks; the first two hold no games.
   A game's first block: 0x80 in the top byte, name (11), language, comment (10), date (4), size (4), then the numbers of its
   other blocks up to a 0, then the contents. The other blocks: 0 in the top byte, then more of the same. */

struct Device { u32 address, size, block, count; };
struct Entry { u8 name[12], comment[11], language; u32 date, size; u16 blocks; };
enum { NotThere = 1, NotFormatted, WriteProtected, Full, NotFound, Exists, Different };


static int findDevice(u32 number, struct Device* device) {
  u32 cartridge = R8(0x24FFFFFF);
  if(number == 0) {
    device->address = 0x20180000, device->size = 0x8000, device->block = 0x40, device->count = 0x200;
  } else if(number == 1 && (cartridge & 0xF0) == 0x20) {
    device->address = 0x24000000, device->size = 0x40000, device->block = (cartridge & 15) == 4 ? 0x400 : 0x200;
    for(u32 i = cartridge & 15; i; i--) device->size <<= 1;
    device->count = divide(device->size, device->block, 0);
  } else return NotThere;
  return 0;
}

static u32 at(const struct Device* device, u32 block, u32 offset) { return device->address + (block * device->block + offset) * 2 + 1; }
static u32 numberOf(u32 address) { return R8(address) << 24 | R8(address + 2) << 16 | R8(address + 4) << 8 | R8(address + 6); }
static void putNumber(u32 address, u32 value) { R8(address) = value >> 24, R8(address + 2) = value >> 16, R8(address + 4) = value >> 8, R8(address + 6) = value; }

static const char formatted[17] = "BackUpRam Format";
static int isFormatted(const struct Device* device) {
  for(u32 i = 0; i < 64; i++) if(R8(at(device, 0, i)) != formatted[i & 15]) return 0;
  return 1;
}
static int openDevice(u32 number, struct Device* device) { return findDevice(number, device) ? NotThere : isFormatted(device) ? 0 : NotFormatted; }

/* A place in a saved game's list of blocks or contents. */
struct Place { u32 block, offset, next; };
enum { FirstPart = 0x22, NextPart = 4 };

/* The number of the game's nth other block. That list goes on in the blocks that it lists. */
static u32 blockOf(const struct Device* device, u32 first, u32 n) {
  u32 inFirst = (device->block - FirstPart) >> 1, inNext = (device->block - NextPart) >> 1;
  if(n < inFirst) { u32 from = at(device, first, FirstPart + n * 2); return R8(from) << 8 | R8(from + 2); }
  u32 which = 0;
  for(n -= inFirst; n >= inNext; n -= inNext) which++;
  u32 from = at(device, blockOf(device, first, which), NextPart + n * 2);
  return R8(from) << 8 | R8(from + 2);
}

static u32 step(const struct Device* device, u32 first, struct Place* place) {
  if(place->offset == device->block) place->block = blockOf(device, first, place->next++), place->offset = NextPart;
  return at(device, place->block, place->offset++);
}

/* Goes past the list. Returns how many blocks are in it. */
static u32 skipList(const struct Device* device, u32 first, struct Place* place) {
  place->block = first, place->offset = FirstPart, place->next = 0;
  for(u32 count = 0;; count++) {
    u32 high = R8(step(device, first, place)), low = R8(step(device, first, place));
    if(!(high | low) || count >= device->count) return count;
  }
}

static int startsGame(const struct Device* device, u32 block) { return R8(at(device, block, 0)) & 0x80; }

static u32 freeBlocks(const struct Device* device) {
  u32 left = device->count - 2;
  struct Place place;
  for(u32 block = 2; block < device->count; block++) if(startsGame(device, block)) left -= skipList(device, block, &place) + 1;
  return (int)left < 0 ? 0 : left;
}

/* Looks for a name, or with "beginning" for any name that starts that way. Returns 0 if there is none from that block on. */
static u32 find(const struct Device* device, const u8* name, u32 from, int beginning) {
  for(u32 block = from; block < device->count; block++) {
    if(!startsGame(device, block)) continue;
    for(u32 i = 0;; i++) {
      if(i == 11) return block;
      u8 has = R8(at(device, block, 4 + i));
      if(!name[i] && (beginning || !has)) return block;
      if(has != name[i]) break;
    }
  }
  return 0;
}

static u32 blocksFor(const struct Device* device, u32 size) { return divide(size + 0x1D, device->block - 6, 0) + 1; }

static int selectPartition(u32 device, u32 partition) { struct Device d; (void)partition; return openDevice(device, &d); }

static int format(u32 number) {
  struct Device device;
  if(findDevice(number, &device)) return NotThere;
  for(u32 i = 0; i < device.size; i++) R8(device.address + i * 2 + 1) = i < 64 ? formatted[i & 15] : 0;
  return 0;
}

static int state(u32 number, u32 wanted, u32* to) {
  struct Device device;
  int problem = openDevice(number, &device);
  if(problem) return problem;
  u32 left = freeBlocks(&device);
  int bytes = (int)((device.block - 6) * left) - 30, after = bytes - (int)wanted;
  to[0] = device.size, to[1] = device.count, to[2] = device.block, to[3] = bytes < 0 ? 0 : bytes, to[4] = left;
  to[5] = after <= 0 ? 0 : divide(after, device.block, 0);
  return 0;
}

static int writeGame(u32 number, const struct Entry* entry, const u8* data, int keep) {
  struct Device device;
  struct Place place;
  int problem = openDevice(number, &device);
  if(problem) return problem;
  u32 old = find(&device, entry->name, 2, 0);
  if(old && keep) return Exists;
  u32 blocks = blocksFor(&device, entry->size), left = freeBlocks(&device);
  if(old) left += skipList(&device, old, &place) + 1;
  if(blocks > left) return Full;
  if(old) R8(at(&device, old, 0)) = 0;

  /* One byte for each block, in the memory that the game lends us for this. */
  u8* taken = (u8*)R32(BACKUP) + 0x40;
  for(u32 i = 0; i < device.count; i++) taken[i] = i < 2;
  for(u32 block = 2; block < device.count; block++) if(startsGame(&device, block)) {
    u32 count = skipList(&device, block, &place);
    taken[block] = 1;
    for(u32 i = 0; i < count; i++) { u32 other = blockOf(&device, block, i); if(other < device.count) taken[other] = 1; }
  }
  #define NEXT(block) do block++; while(taken[block])
  u32 first = 1;
  NEXT(first);
  for(u32 i = 0; i < 11; i++) R8(at(&device, first, 4 + i)) = entry->name[i];
  R8(at(&device, first, 15)) = entry->language;
  for(u32 i = 0; i < 10; i++) R8(at(&device, first, 16 + i)) = entry->comment[i];
  putNumber(at(&device, first, 26), entry->date);
  putNumber(at(&device, first, 30), entry->size);

  u32 listed = first, offset = FirstPart, block = first;
  #define PUT(value) do { \
      if(offset == device.block) { NEXT(block); offset = NextPart; for(u32 z = 0; z < 4; z++) R8(at(&device, block, z)) = 0; } \
      R8(at(&device, block, offset++)) = (value); } while(0)
  for(u32 i = 1; i < blocks; i++) { NEXT(listed); PUT(listed >> 8); PUT(listed); }
  PUT(0); PUT(0);
  for(u32 i = 0; i < entry->size; i++) PUT(data[i]);
  R8(at(&device, first, 0)) = 0x80;  /* last, so that a half-written game doesn't count */
  return 0;
}

static int readOrCompare(u32 number, const u8* name, u8* data, int compare) {
  struct Device device;
  struct Place place;
  int problem = openDevice(number, &device);
  if(problem) return problem;
  u32 first = find(&device, name, 2, 0);
  if(!first) return NotFound;
  skipList(&device, first, &place);
  for(u32 left = numberOf(at(&device, first, 30)); left; left--, data++) {
    u8 value = R8(step(&device, first, &place));
    if(!compare) *data = value;
    else if(*data != value) return Different;
  }
  return 0;
}
static int readGame(u32 number, const u8* name, u8* data) { return readOrCompare(number, name, data, 0); }
static int verifyGame(u32 number, const u8* name, u8* data) { return readOrCompare(number, name, data, 1); }

static int deleteGame(u32 number, const u8* name) {
  struct Device device;
  int problem = openDevice(number, &device);
  if(problem) return problem;
  u32 block = find(&device, name, 2, 0);
  if(!block) return NotFound;
  R8(at(&device, block, 0)) = 0;
  return 0;
}

static int listGames(u32 number, const u8* name, u32 room, struct Entry* to) {
  struct Device device;
  if(openDevice(number, &device)) return 0;
  u32 count = 0;
  for(u32 block = 1; (block = find(&device, name, block + 1, 1)); ) count++;
  if(count > room) return -(int)count;
  for(u32 block = 1; (block = find(&device, name, block + 1, 1)); to++) {
    for(u32 i = 0; i < 11; i++) to->name[i] = R8(at(&device, block, 4 + i));
    for(u32 i = 0; i < 10; i++) to->comment[i] = R8(at(&device, block, 16 + i));
    to->name[11] = 0, to->comment[10] = 0;
    to->language = R8(at(&device, block, 15));
    to->date = numberOf(at(&device, block, 26)), to->size = numberOf(at(&device, block, 30));
    to->blocks = blocksFor(&device, to->size);
  }
  return count;
}

/* Dates count minutes from the start of 1980. A date in parts: years after 1980, month, day, hour, minute, day of the week. */
static const u8 monthDays[12] = {31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31};

static void getDate(u32 date, u8* to) {
  u32 minute, hour, week, year = 0, month = 0;
  u32 days = divide(divide(date, 60, &minute), 24, &hour);
  divide(days + 2, 7, &week);
  for(u32 length; days >= (length = year & 3 ? 365 : 366); year++) days -= length;
  for(u32 length; days >= (length = monthDays[month] + (month == 1 && !(year & 3))); month++) days -= length;
  to[0] = year, to[1] = month + 1, to[2] = days + 1, to[3] = hour, to[4] = minute, to[5] = week;
}

static u32 setDate(const u8* from) {
  u32 days = from[0] * 365 + ((from[0] + 3) >> 2) + from[2] - 1;
  for(int month = 1; month < from[1] && month < 12; month++) days += monthDays[month - 1] + (month == 2 && !(from[0] & 3));
  return (days * 24 + from[3]) * 60 + from[4];
}

static void startBackup(u32 library, u32* work, u16* devices) {
  (void)library;
  static const void* const functions[12] = {nothing, selectPartition, format, state, writeGame, readGame, deleteGame, listGames, verifyGame, getDate, setDate, nothing};
  struct Device device;
  R32(BACKUP) = (u32)work;
  for(int i = 0; i < 12; i++) work[i] = (u32)functions[i];
  int cartridge = !findDevice(1, &device);
  devices[0] = 1, devices[1] = 1, devices[2] = cartridge ? 2 : 0, devices[3] = cartridge, devices[4] = 0, devices[5] = 0;
}

/* ---- Starting */

static int checkMovieCard(void) { cd(0xE100, 1, 0, 0); return ANSWER(1) == 2 ? 0 : -1; }

/* Games end this way, where the real console shows its CD player. */
static void restart(void) { setStatus(0xF0); smpc(0x03); jump((u32)_start, 0x06002000); }

static u32 original(u32 index) {
  u32 offset = index * 4;
  if(offset < 0x200 || (offset >= 0x400 && offset < 0x600)) {
    u32 vector = (offset & 0x3FF) >> 2;
    static const u8 errors[11] = {[4] = 1, [6] = 1, [9] = 1, [10] = 1};
    if(vector < 11 && errors[vector]) return (u32)stop;
    if(offset < 0x400 && vector >= 0x40 && vector < 0x60) return (u32)scu_entries + (vector - 0x40) * 8;
    return (u32)ignore;
  }
  switch(offset) {
  case 0x250: return (u32)slave_waits;  /* where a game puts the address at which the second CPU should begin */
  case 0x26C: return (u32)restart;
  case 0x274: return (u32)checkMovieCard;
  case 0x280: return (u32)setPriorities;
  case 0x2AC: case 0x324: case 0x354: return 0;
  case 0x300: return (u32)setScuInterrupt;
  case 0x304: return (u32)getScuInterrupt;
  case 0x310: return (u32)setInterrupt;
  case 0x314: return (u32)getInterrupt;
  case 0x320: return (u32)changeClock;
  case 0x330: return (u32)takeSemaphore;
  case 0x334: return (u32)clearSemaphore;
  case 0x340: return (u32)setMask;
  case 0x344: return (u32)changeMask;
  case 0x348: return 0xFFFFFFFF;
  case 0x358: return (u32)startBackup;
  }
  return (u32)nothing;
}

static void setUpCpu(int second) {
  R32(0xFFFFFFE0) = 0xA55A03F1, R32(0xFFFFFFE4) = 0xA55A00FC, R32(0xFFFFFFE8) = 0xA55A5555, R32(0xFFFFFFEC) = 0xA55A0070;
  R16(0xFFFFFEE0) = !second;  /* the SCU tells the first CPU which interrupt it is */
  R16(0xFFFFFEE2) = 0, R16(0xFFFFFE60) = 0x0F00;
  R16(0xFFFFFE62) = 0x6061, R16(0xFFFFFE64) = 0x6263, R16(0xFFFFFE66) = 0x6465, R16(0xFFFFFE68) = 0x6600, R16(0xFFFFFEE4) = 0x6869;
  R32(0xFFFFFFA8) = 0x6C, R32(0xFFFFFFA0) = 0x6D, R32(0xFFFFFF0C) = 0x6E;
}

static u32 numberHere(const u8* at) { return at[0] << 24 | at[1] << 16 | at[2] << 8 | at[3]; }

USED void slave(void) {
  setStatus(0xF0);
  setUpCpu(1);
  R8(0xFFFFFE10) = 0x81;
  setVectorBase(SLAVE_VECTORS);
  u32 stack = R32(0x20000000 | SLAVE_STACK);
  jump(R32(0x26000250), stack ? stack : 0x06001000);
}

static void clear(u32 from, u32 size) { for(u32 end = from + size; from < end; from += 4) R32(from) = 0; }

USED void master(void) {
  setStatus(0xF0);
  setUpCpu(0);
  R8(0x25D00000) = 0;
  R16(0x25D00002) = 0;
  /* All memory but the part that holds our own stack. */
  clear(0x20200000, 0x100000), clear(0x26000000, 0x1000), clear(0x26002000, 0xFE000);
  clear(0x25C00000, 0x80000), clear(0x25E00000, 0x80000), clear(0x25F00000, 0x1000);
  for(u32 i = 0; i < 0x200; i++) R32(SYSTEM + i * 4) = original(i);
  for(u32 i = 0; i < 32; i++) R32(HANDLERS + i * 4) = (u32)nothing;
  setPriorities(priorities);
  setVectorBase(SYSTEM);
  resetScu();
  R32(SCU + 0xA0) = 0xFFFFFFFF;
  resetPicture();
  smpc(0x19);  /* the reset button works */

  /* The disc's own start-up program, then its first file, which that program runs. */
  u8* boot = (u8*)0x06002000;
  do {
    startDisc();
    readDisc(0, 16, (u32)boot);
  } while(R32(boot) != 0x53454741);  /* SEGA */
  #define BOOT(at) R32(boot + (at))
  u32 stack = BOOT(0xE8), to = BOOT(0xF0);
  R32(SLAVE_STACK) = BOOT(0xEC);
  u8* sector = (u8*)0x06010000;
  readDisc(16, 1, (u32)sector);
  readDisc(numberHere(sector + 0x9C + 6), 1, (u32)sector);
  for(u8* file = sector; file[0]; file += file[0]) {
    if(file[25] & 2) continue;  /* a folder */
    u32 place = numberHere(file + 6), size = numberHere(file + 14);
    u32 sectors = (size + 2047) >> 8;
    __asm__("" : "+r"(sectors));  /* keeps the compiler from joining the two into an instruction that this CPU lacks */
    readDisc(place, sectors >> 3, to);
    break;
  }
  stopDisc();
  jump(0x06002E00, stack ? stack : 0x06002000);
}
