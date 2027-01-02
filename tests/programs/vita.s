@ What a PS Vita program says about itself: where it starts, and the system functions it uses.
@ Addresses inside sce_module_info count from the start of the program.
	.syntax unified
	.set base, 0x81000000

	.section .start, "a"
	.global module
module:
	.hword 0, 0x0101
	.ascii "RichEMU test"
	.space 15
	.byte 0
	.word 0, exports - base, exports_end - base, imports - base, imports_end - base, 0x52494348
	.word 0, 0, 0
	.word main - base, 0
	.word 0, 0, 0, 0

exports:
	.hword 0x20, 0, 0x8000, 1
	.word 1, 0, 0, 0, export_nids, export_entries
exports_end:
export_nids:
	.word 0x935CD196, 0x6C2224BA
export_entries:
	.word main, module

	.set COUNT, 0
	.macro function name, nid
	.set COUNT, COUNT + 1
	.section .stubs, "ax"
	.balign 4
	.global \name
	.type \name, %function
	.arm
\name:
	.word 0xE3E00000, 0xE12FFF1E, 0xE1A00000, 0
	.section .nids, "a"
	.word \nid
	.section .entries, "a"
	.word \name
	.endm

	.section .nids, "a"
nids:
	.section .entries, "a"
entries:
	function sceDisplaySetFrameBuf, 0x7A410B64
	function sceDisplayWaitVblankStart, 0x5795E898
	function sceCtrlPeekBufferPositive, 0xA9C3CED6
	function sceCtrlSetSamplingMode, 0xA497B150
	function sceTouchPeek, 0xFF082DF0
	function sceTouchSetSamplingState, 0x1B9C5D14
	function sceAudioOutOpenPort, 0x5BC341E4
	function sceAudioOutOutput, 0x02DB3F5F
	function sceKernelAllocMemBlock, 0xB9D5EBDE
	function sceKernelGetMemBlockBase, 0xB8EF5818
	function sceKernelCreateThread, 0xC5C11EE7
	function sceKernelStartThread, 0xF08DE149
	function sceKernelExitProcess, 0x7595D9AA
	function sceIoOpen, 0x6C60AC61
	function sceIoRead, 0xFDB32293
	function sceIoWrite, 0x34EFD876
	function sceIoClose, 0xC70B8886

	.section .start, "a"
imports:
	.hword 0x34, 1, 0, COUNT, 0, 0
	.word 0, 0, library, 0, nids, entries, 0, 0, 0, 0
imports_end:
library:
	.asciz "RichEMU"
	.balign 4
