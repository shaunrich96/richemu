# What both of a PlayStation 2's processors find when it is switched on. They tell themselves apart by their number.
.set noreorder
.set noat
.section .start, "ax"
boot:
  mfc0 $8, $15
  nop
  andi $8, $8, 0xFF00
  beqz $8, io
  nop
  lui $8, 0x7040
  mtc0 $8, $12
  .word 0x0000040F        # sync.p
  lui $29, 0xA010
  lui $8, 0xBFC0
  ori $8, $8, 0x1000
  jr $8
  nop
io:
  mtc0 $0, $12
  lui $29, 0xA010
  lui $8, 0xBFC0
  ori $8, $8, 0x8000
  jr $8
  nop

# A call to the BIOS only tells the emulator which television there is.
.org 0x380
  mfc0 $26, $14
  addiu $26, $26, 4
  mtc0 $26, $14
  .word 0x0000040F
  .word 0x42000018        # eret
  nop
