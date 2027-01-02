/* The program on a GameCube disc that loads the game: the console asks it, piece by piece, what to read. */
__asm__(".section .start,\"ax\"; .globl _start; _start: b entry; .text");
static void init(void* report) {}
static int next(unsigned* address, unsigned* size, unsigned* offset) {
  static int done __attribute__((section(".data")));
  *address = 0x80010000; *size = SIZE; *offset = 0x4000;
  return !done++;
}
static unsigned finish(void) { return 0x80010000; }
void entry(void** a, void** b, void** c) { *a = init; *b = next; *c = finish; }
