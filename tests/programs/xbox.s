# What an Xbox finds when it is switched on and has no boot ROM: the last 16 bytes of the BIOS, in 16-bit mode.
# Everything here runs at the end of the address space. The C program is copied to memory from the start of the BIOS.
.section .boot, "ax"
.code16
boot:
  cli
  lgdtl %cs:descriptor - boot + 0xFF00
  movl $0x11, %eax
  movl %eax, %cr0
  ljmpl $8, $start32 - boot + 0xFFFFFF00
.code32
start32:
  movw $16, %ax
  movw %ax, %ds
  movw %ax, %es
  movw %ax, %ss
  movl $0x200000, %esp
  cld
  movl $0xFFFC0000, %esi
  movl $0x100000, %edi
  movl $0x4000, %ecx
  rep movsl
  movl $0x100000, %eax
  jmp *%eax
.align 8
table:
  .quad 0, 0x00CF9A000000FFFF, 0x00CF92000000FFFF
descriptor:
  .word 23
  .long table - boot + 0xFFFFFF00
.org 0xF0
.code16
  jmp boot
.org 0x100
