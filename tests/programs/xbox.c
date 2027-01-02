/* A test game for the Xbox, which stands in for the BIOS too: it brings up the hardware by itself.
   The screen is blue, and red while A is held on the first controller. The disc says whether the processor or the
   graphics chip draws it; the graphics chip adds a green square at 64,64.
   0x150000 frames since the start   0x150004 first words of the disc's sector 33   0x150008 starts counted on the hard disk
   0x150010 state of the controllers, 32 bytes for each of the four sockets: whether there is one, then its report */
typedef unsigned char u8;
typedef unsigned short u16;
typedef unsigned u32;
#define R32(a) (*(volatile u32 *)(a))
#define R8(a) (*(volatile u8 *)(a))
#define GPU 0xFD000000
#define RAMIN (GPU + 0x700000)
#define USB 0xFED00000
#define SCREEN 0x3000000
#define PUSH 0x2000000

static inline void out8(u16 port, u8 v) { __asm__ volatile("outb %0,%1" ::"a"(v), "Nd"(port)); }
static inline void out32(u16 port, u32 v) { __asm__ volatile("outl %0,%1" ::"a"(v), "Nd"(port)); }
static inline u8 in8(u16 port) { u8 v; __asm__ volatile("inb %1,%0" : "=a"(v) : "Nd"(port)); return v; }
static inline u16 in16(u16 port) { u16 v; __asm__ volatile("inw %1,%0" : "=a"(v) : "Nd"(port)); return v; }
static inline void out16(u16 port, u16 v) { __asm__ volatile("outw %0,%1" ::"a"(v), "Nd"(port)); }
static u32 cycles(void) { u32 low; __asm__ volatile("rdtsc" : "=a"(low)::"edx"); return low; }
static void wait(u32 ms) { for (; ms; ms--) for (u32 start = cycles(); cycles() - start < 733333;) ; }

__asm__(".section .start,\"ax\"\n jmp main\n.text");

static void pci(u32 bus, u32 slot, u32 reg, u32 v) { out32(0xCF8, 0x80000000 | bus << 16 | slot << 11 | reg); out32(0xCFC, v); }

/* ---- the picture */

static void crtc(u8 index, u8 v) { R8(GPU + 0x6013D4) = index; R8(GPU + 0x6013D5) = v; }

static void video(void) {
  pci(0, 30, 0x18, 0x00010100), pci(0, 30, 0x20, 0xFDF0FD00), pci(0, 30, 0x24, 0xF7F0F000), pci(0, 30, 4, 7);
  pci(1, 0, 0x10, GPU), pci(1, 0, 0x14, 0xF0000000), pci(1, 0, 4, 7);
  R32(GPU + 0x200) = 0xFFFFFFFF;
  crtc(0x11, 0), crtc(1, 79), crtc(0x12, 479 & 255), crtc(7, 2 | 0x10), crtc(9, 0x40), crtc(0x18, 255);
  crtc(0x13, 0x40), crtc(0x19, 0x20), crtc(0x28, 3), crtc(0x39, 255);
  R8(GPU + 0xC03CE) = 5, R8(GPU + 0xC03CF) = 0x40;
  R8(GPU + 0xC03CE) = 6, R8(GPU + 0xC03CF) = 5;
  R8(GPU + 0xC03C4) = 1, R8(GPU + 0xC03C5) = 1;
  (void)R8(GPU + 0x6013DA);
  R8(GPU + 0x6013C0) = 0x20;
  R32(GPU + 0x600800) = SCREEN;
}

/* ---- the graphics chip: one channel, one 3D object, one memory object, and a list of commands */

static u32 put;
static void object(u32 handle, u32 at) {
  R32(RAMIN + 0x10000 + (handle & 0x7FF) * 8) = handle, R32(RAMIN + 0x10004 + (handle & 0x7FF) * 8) = 0x80010000 | at >> 4;
}
static void send(u32 v) { R32(PUSH + put) = v; put += 4; }
static void method(u32 name, u32 v) { send(1 << 18 | name); send(v); }
static void run(void) { R32(GPU + 0x3240) = put; while (R32(GPU + 0x3244) != put) ; }

static void graphics(void) {
  R32(RAMIN + 0x11000) = 0x0000B03D, R32(RAMIN + 0x11004) = 0x03FFFFFF, R32(RAMIN + 0x11008) = 3;        /* all memory */
  R32(RAMIN + 0x11010) = 0x0000B03D, R32(RAMIN + 0x11014) = 0x000FFFFF, R32(RAMIN + 0x11018) = PUSH | 3; /* the commands */
  R32(RAMIN + 0x11020) = 0x97, R32(RAMIN + 0x11024) = 0, R32(RAMIN + 0x11028) = 0;
  object(3, 0x11000), object(13, 0x11020);
  R32(GPU + 0x2210) = 0x03000100;
  R32(GPU + 0x2504) = 1;
  R32(GPU + 0x400144) = 0x10010000; /* channel 0 is the current one */
  R32(GPU + 0x400148) = 0;
  R32(GPU + 0x400720) = 1;
  R32(GPU + 0x3204) = 0x100;
  R32(GPU + 0x322C) = 0x1101;
  R32(GPU + 0x3240) = R32(GPU + 0x3244) = 0;
  R32(GPU + 0x3250) = 1, R32(GPU + 0x3200) = 1, R32(GPU + 0x3220) = 1;
  method(0, 13);
  method(0x194, 3), method(0x198, 3);
  method(0x200, 640 << 16), method(0x204, 480 << 16);
  method(0x208, 5 | 2 << 4 | 1 << 8), method(0x20C, 2560 | 2560 << 16);
  method(0x210, SCREEN), method(0x214, SCREEN + 0x200000);
  method(0x358, 0x01010101);
  run();
}

static void rectangle(u32 x, u32 y, u32 width, u32 height, u32 color) {
  method(0x1D98, x | (x + width - 1) << 16), method(0x1D9C, y | (y + height - 1) << 16);
  method(0x1D90, color), method(0x1D94, 0xF0);
}

static void draw(u32 color, int chip) {
  if (!chip) { for (u32 i = 0; i < 640 * 480; i++) R32(SCREEN + i * 4) = color; return; }
  if (put > 0xF0000) { send(1); run(), put = 0; R32(GPU + 0x3240) = 0; while (R32(GPU + 0x3244)) ; }
  rectangle(0, 0, 640, 480, color), rectangle(64, 64, 64, 64, 0x00FF00);
  method(0x110, 0);
  run();
}

/* ---- the disks */

static int ready(void) { u8 s; for (int i = 0; i < 10000000; i++) if (!((s = in8(0x1F7)) & 0x80)) { if (s & 1) return 0; if (s & 8) return 1; } return 0; }

static int disk(u32 sector, u16 *data, int write) {
  out8(0x1F6, 0xE0), out8(0x1F2, 1), out8(0x1F3, sector), out8(0x1F4, sector >> 8), out8(0x1F5, sector >> 16), out8(0x1F7, write ? 0x30 : 0x20);
  if (!ready()) return 0;
  for (int i = 0; i < 256; i++) if (write) out16(0x1F0, data[i]); else data[i] = in16(0x1F0);
  while (in8(0x1F7) & 0x80) ;
  if (write) { out8(0x1F7, 0xE7); while (in8(0x1F7) & 0x80) ; }
  return 1;
}

static int disc(u32 sector, u16 *data) {
  u8 command[12] = {0x28, 0, sector >> 24, sector >> 16, sector >> 8, sector, 0, 0, 1, 0, 0, 0};
  out8(0x1F6, 0xB0), out8(0x1F1, 0), out8(0x1F4, 0), out8(0x1F5, 8), out8(0x1F7, 0xA0);
  if (!ready()) return 0;
  for (int i = 0; i < 12; i += 2) out16(0x1F0, command[i] | command[i + 1] << 8);
  if (!ready()) return 0;
  for (int i = 0; i < 1024; i++) data[i] = in16(0x1F0);
  return 1;
}

/* ---- the controllers: every one is a USB hub behind the console's own hub, with the buttons in its first socket */

static volatile u32 area[64] __attribute__((aligned(256))), ed[4] __attribute__((aligned(16))), td[4][4] __attribute__((aligned(16)));
static volatile u8 setup[8], buffer[64];

static int control(u32 device, u32 packet, u32 type, u32 request, u32 value, u32 index, u32 length) {
  u32 in = type & 0x80, stages = 0;
  setup[0] = type, setup[1] = request, setup[2] = value, setup[3] = value >> 8, setup[4] = index, setup[5] = index >> 8, setup[6] = length, setup[7] = 0;
#define STAGE(flags, data, size) (td[stages][0] = 0xF0E00000 | (flags), td[stages][1] = (size) ? (u32)(data) : 0, td[stages][2] = (u32)td[stages + 1], td[stages][3] = (size) ? (u32)(data) + (size)-1 : 0, stages++)
  STAGE(2 << 24, setup, 8);
  if (length) STAGE(3 << 24 | (in ? 2 : 1) << 19 | 1 << 18, buffer, length);
  STAGE(3 << 24 | (in ? 1 : 2) << 19, 0, 0);
  ed[0] = device | packet << 16, ed[1] = (u32)td[stages], ed[2] = (u32)td[0], ed[3] = 0;
  R32(USB + 0x20) = (u32)ed;
  R32(USB + 4) |= 0x10;
  R32(USB + 8) = 2;
  for (int i = 0; i < 50; i++) { if ((ed[2] & ~15) == ed[1] || ed[2] & 1) break; wait(1); }
  int good = (ed[2] & ~15) == ed[1] && !(ed[2] & 1);
  R32(USB + 4) &= ~0x10;
  wait(2);
  return good;
}

static u32 devices;
/* The new device answers as number 0 once its socket is reset. */
static u32 address(void) {
  wait(5);
  if (!control(0, 8, 0, 5, devices + 1, 0, 0)) return 0;
  wait(5);
  control(devices + 1, 8, 0, 9, 1, 0, 0);
  return ++devices;
}

static u32 plugged(u32 hub, u32 socket) {
  if (!control(hub, 8, 0xA3, 0, 0, socket, 4) || !(buffer[0] & 1)) return 0;
  control(hub, 8, 0x23, 3, 4, socket, 0);
  wait(15);
  control(hub, 8, 0x23, 1, 20, socket, 0);
  return address();
}

static u32 hub, pads[4];
static void usb(void) {
  pci(0, 2, 0x10, USB), pci(0, 2, 4, 7);
  R32(USB + 8) = 1;
  wait(1);
  R32(USB + 0x18) = (u32)area;
  R32(USB + 0x34) = 0xA7782EDF, R32(USB + 0x40) = 0x2A2F;
  R32(USB + 4) = 0x80;
  R32(USB + 0x50) = 0x10000;
  wait(20);
  if (!(R32(USB + 0x54) & 1)) return;
  R32(USB + 0x54) = 0x10;
  wait(15);
  R32(USB + 0x54) = 0x1F0000;
  hub = address();
  for (u32 i = 1; hub && i <= 4; i++) control(hub, 8, 0x23, 3, 8, i, 0);
}

static void look(u32 socket) { /* for a controller that has just been plugged in */
  u32 inner = plugged(hub, socket);
  if (!inner) return;
  for (u32 i = 1; i <= 3; i++) control(inner, 8, 0x23, 3, 8, i, 0);
  wait(5);
  pads[socket - 1] = plugged(inner, 1);
}

int main(void) {
  static u16 sector[1024];
  volatile u32 *words = (u32 *)sector;
  for (u32 i = 0x150000; i < 0x150100; i += 4) R32(i) = 0;
  video();
  pci(0, 9, 4, 5);
  out8(0x3F6, 2);
  if (disc(33, sector)) R32(0x150004) = words[0];
  if (disk(0x200, sector, 0)) { if (words[0] != 0x48434952) words[0] = 0x48434952, words[1] = 0; words[1]++; R32(0x150008) = words[1]; disk(0x200, sector, 1); }
  pci(0, 5, 0x10, 0xFE800000), pci(0, 5, 4, 6);
  for (u32 list = 0xFE802054; list < 0xFE802078; list += 4) R32(list) = 0xFFFF; /* no voices */
  R32(0xFE802000) = 0x18; /* the sound chip runs, silently */
  int chip = R32(0x150004) == 0x20555047;
  if (chip) graphics();
  usb();
  for (u32 frame = 0;; frame++) {
    for (u32 i = 0; i < 4; i++) {
      u32 report = 0x150010 + i * 32;
      if (!pads[i] && hub && frame % 16 == i) look(i + 1);
      if (!pads[i]) continue;
      if (control(pads[i], 32, 0xA1, 1, 0x100, 0, 20)) { R32(report) = 1; for (u32 k = 0; k < 20; k++) R8(report + 4 + k) = buffer[k]; }
    }
    draw(R8(0x150010 + 64 + 4 + 4) ? 0xFF0000 : 0x0000FF, chip);
    R32(0x150000)++;
    while (!(R32(GPU + 0x600100) & 1)) ;
    R32(GPU + 0x600100) = 1;
  }
}
