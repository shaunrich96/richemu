.section .start, "ax"
.arm
.global _start
_start: b begin
.space 0xBC
begin: ldr sp, =0x03007F00
  bl main
