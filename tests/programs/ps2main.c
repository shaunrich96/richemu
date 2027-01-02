/* PlayStation 2, main processor. Every frame: counter + 1 in memory, a blue picture with a green square and a textured one; holding Circle turns it red. */
typedef volatile unsigned u32;
#define R32(a) (*(u32*)(0xB0000000 + (a)))
#define MEMORY ((u32*)0xA0150000)
#define PACKET ((u32*)0xA0160000)

static void set(unsigned address, unsigned low, unsigned high) {
  u32 value[2] __attribute__((aligned(8))) = {low, high};
  __asm__ volatile(".set push\n.set mips3\nld $8, 0(%0)\nsd $8, 0(%1)\n.set pop" :: "r"(value), "r"(0xB2000000 + address) : "$8", "memory");
}

static u32* put(u32* to, unsigned reg, unsigned low, unsigned high) { to[0] = low; to[1] = high; to[2] = reg; to[3] = 0; return to + 4; }

static u32* square(u32* to, unsigned color, int x, int y, int width, int height) {
  to = put(to, 0x01, color, 0x3F800000);
  to = put(to, 0x05, x << 4 | y << 20, 0);
  return put(to, 0x05, (x + width) << 4 | (y + height) << 20, 0);
}

/* A 16x16 texture of vertical stripes, sent to the graphics chip and drawn 64x64 in the middle of the top. */
static u32* texture(u32* to) {
  to = put(to, 0x50, 0, 0x3000 | 1 << 16);
  to = put(to, 0x51, 0, 0);
  to = put(to, 0x52, 16, 16);
  to = put(to, 0x53, 0, 0);
  for(int i = 0; i < 128; i++) to = put(to, 0x54, i & 1 ? 0x80FFFFFF : 0x80808080, i & 1 ? 0x80FFFFFF : 0x80808080);
  to = put(to, 0x3F, 0, 0);
  to = put(to, 0x06, 0x3000 | 1 << 14 | 4 << 26 | 4u << 30, 4 >> 2 | 1 << 2 | 1 << 3);
  to = put(to, 0x14, 0, 0);
  to = put(to, 0x00, 6 | 1 << 4 | 1 << 8, 0);
  to = put(to, 0x01, 0x80808080, 0x3F800000);
  to = put(to, 0x03, 0, 0);
  to = put(to, 0x05, 288 << 4 | 32 << 20, 0);
  to = put(to, 0x03, 16 << 4 | 16 << 20, 0);
  to = put(to, 0x05, 352 << 4 | 96 << 20, 0);
  return put(to, 0x00, 6, 0);
}

__attribute__((section(".start"))) void main(void) {
  for(int i = 0; i < 16; i++) MEMORY[i] = 0;
  R32(0xE000) = 1; /* DMA on */
  set(0x1000, 0x200, 0); /* graphics reset */
  __asm__ volatile("li $3, 2\nli $4, 1\nli $5, 2\nli $6, 1\nsyscall\nnop" ::: "$3", "$4", "$5", "$6", "$26");
  set(0x20, 1, 0);                                  /* interlaced, NTSC */
  set(0x90, 10 << 9, 0);
  set(0xA0, 636 | 50 << 12 | 3 << 23, 2559 | 447 << 12);
  set(0xE0, 0, 0);
  set(0x00, 0xFF66, 0);
  for(;;) {
    while(!(R32(0x2001000) & 8));
    set(0x1000, 8, 0);
    unsigned count = ++MEMORY[0], word = R32(0xF210);
    if(word >> 24 < 8) MEMORY[word >> 24] = word & 0xFFFFFF;
    int red = MEMORY[1] & 0x20;
    u32* to = PACKET + 4;
    to = put(to, 0x4C, 10 << 16, 0);
    to = put(to, 0x4E, 200, 1);
    to = put(to, 0x18, 0, 0);
    to = put(to, 0x40, 639 << 16, 447 << 16);
    to = put(to, 0x1A, 1, 0);
    to = put(to, 0x46, 1, 0);
    to = put(to, 0x47, 0x30000, 0);
    to = put(to, 0x00, 6, 0);
    to = square(to, red ? 0x800000FF : 0x80FF0000, 0, 0, 640, 448);
    to = square(to, 0x8000FF00, 32, 32, 64, 64);
    to = texture(to);
    unsigned rows = (to - PACKET) / 4;
    PACKET[0] = 0x8000 | (rows - 1); PACKET[1] = 0x10000000; PACKET[2] = 0xE; PACKET[3] = 0;
    R32(0xA010) = (unsigned)PACKET & 0x1FFFFFFF;
    R32(0xA020) = rows;
    R32(0xA000) = 0x101;
    while(R32(0xA000) & 0x100);
    MEMORY[8] = count;
  }
}
