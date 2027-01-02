# What the PlayStation 3 expects at the start of a program, for ps3.c. Loaded at 0x10000.
.section .start, "ax"
entry:          .long _start, 0                        # where to begin, and a table this program doesn't have
                .long 0, 0
.globl facts
facts:          .fill 12, 4, 0                         # at 0x10010, read by the tests

# About the process: size, mark, version, SDK, priority, stack, pages of 1 MB
.globl process
process:        .long 0x20, 0x13bcc5f6, 0x330000, 0x330001, 1001, 0x10000, 0x100000, 0
.globl libraries
libraries:      .long 0x40, 0x1b434cec, 1, 0, 0, 0, stubs, stubs_end
                .long 0x01010000, 0, 0, 0, 0, 0, 0, 0

.macro library name, label, count
                .byte 0x2c, 0
                .short 1, 9, \count, 0, 0
                .long 0, \name, numbers_\label, slots_\label, 0, 0, 0, 0
.endm
stubs:
                library name_user, user, 1
                library name_io, io, 3
                library name_audio, audio, 4
                library name_video, video, 1
                library name_gcm, gcm, 7
stubs_end:
name_user:      .asciz "sysPrxForUser"
name_io:        .asciz "sys_io"
name_audio:     .asciz "cellAudio"
name_video:     .asciz "cellSysutil"
name_gcm:       .asciz "cellGcmSys"
.balign 4
# The console finds its functions by a number made from their names, and puts their addresses in the slots.
numbers_user:   .long 0xe6f2c1e7                       # sys_process_exit, which every real program has too
numbers_io:     .long 0x1cf98800, 0x8b72cda1, 0xf65544ee
numbers_audio:  .long 0x0b168f92, 0xcd7bc431, 0x74a66af0, 0x89be28f2
numbers_video:  .long 0x0bae8772
numbers_gcm:    .long 0x15bae46b, 0xe315a0b2, 0xa53d12ae, 0x4ae8d215, 0x21397818, 0xa547adde, 0x21ac3697

.globl _start
_start:         bl main
1:              b 1b

.macro function name
slot_\name:     .long 0
.endm
.macro caller name
.globl \name
\name:          mflr 0
                stw 0, 4(1)
                stwu 1, -144(1)
                lis 12, slot_\name@ha
                lwz 12, slot_\name@l(12)
                lwz 0, 0(12)
                lwz 2, 4(12)
                mtctr 0
                bctrl
                addi 1, 1, 144
                lwz 0, 4(1)
                mtlr 0
                blr
.endm
slots_user:     function sys_process_exit
slots_io:
                .irp name, cellPadInit, cellPadGetData, cellPadSetActDirect
                function \name
                .endr
slots_audio:
                .irp name, cellAudioInit, cellAudioPortOpen, cellAudioGetPortConfig, cellAudioPortStart
                function \name
                .endr
slots_video:    function cellVideoOutConfigure
slots_gcm:
                .irp name, _cellGcmInitBody, cellGcmGetConfiguration, cellGcmSetDisplayBuffer, cellGcmSetFlipMode, _cellGcmSetFlipCommand, cellGcmGetControlRegister, cellGcmAddressToOffset
                function \name
                .endr

                .irp name, cellPadInit, cellPadGetData, cellPadSetActDirect, cellAudioInit, cellAudioPortOpen, cellAudioGetPortConfig, cellAudioPortStart, cellVideoOutConfigure, _cellGcmInitBody, cellGcmGetConfiguration, cellGcmSetDisplayBuffer, cellGcmSetFlipMode, _cellGcmSetFlipCommand, cellGcmGetControlRegister, cellGcmAddressToOffset
                caller \name
                .endr
