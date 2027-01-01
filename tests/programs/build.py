#!/usr/bin/env python3
"""Builds the test games in this folder into tests/RichEmu.Tests/Programs. Only needed after changing one.

On Ubuntu: apt install gcc-arm-none-eabi
"""
import struct, subprocess, sys, tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
OUT = HERE.parent / "RichEmu.Tests/Programs"
TEMP = Path(tempfile.mkdtemp())


def compile(prefix, name, sources, address, *flags):
    """Returns the program as it should sit in memory from the given address."""
    elf, raw = TEMP / f"{name}.elf", TEMP / f"{name}.bin"
    script = TEMP / f"{name}.ld"
    script.write_text("SECTIONS { . = %#x; .all : { *(.start) *(.text*) *(.rodata*) *(.id) *(.data*) *(.sdata*) *(.bss*) *(.sbss*) *(COMMON) } /DISCARD/ : { *(*) } }" % address)
    subprocess.run([f"{prefix}-gcc", "-Os", "-ffreestanding", "-nostdlib", "-fno-builtin", "-static", "-Wl,--build-id=none", *flags, "-T", script, "-o", elf, *[HERE / s for s in sources]], check=True)
    subprocess.run([f"{prefix}-objcopy", "-O", "binary", "--set-section-flags", ".all=alloc,load,contents", elf, raw], check=True)
    return raw.read_bytes()


def crc16(data):
    crc = 0xFFFF
    for byte in data:
        crc ^= byte
        for _ in range(8):
            crc = crc >> 1 ^ 0xA001 if crc & 1 else crc >> 1
    return crc


def gba():
    rom = bytearray(compile("arm-none-eabi", "gba", ["gba.s", "gba.c"], 0x08000000, "-marm", "-mcpu=arm7tdmi").ljust(0x8000, b"\0"))
    rom[0xA0:0xAC] = b"RICHEMU TEST"
    rom[0x04:0x08] = bytes([0x24, 0xFF, 0xAE, 0x51])  # the first bytes of the mark every game carries
    rom[0xB2] = 0x96
    rom[0xBD] = -(sum(rom[0xA0:0xBD]) + 0x19) & 0xFF
    return rom


def ds():
    flags = ["-marm", "-Wl,--defsym=_start=main", "-ffunction-sections"]
    arm9 = compile("arm-none-eabi", "ds9", ["ds9.c"], 0x02000900, *flags, "-mcpu=arm946e-s", "-e", "main")
    arm9 = bytes(0x800) + arm9  # emulators wipe the first 2 KB of an unencrypted game's "secure area"
    arm7 = compile("arm-none-eabi", "ds7", ["ds7.c"], 0x02380000, *flags, "-mcpu=arm7tdmi", "-e", "main")
    entry = lambda name: int(next(l for l in subprocess.check_output(["arm-none-eabi-nm", TEMP / f"{name}.elf"], text=True).splitlines() if l.endswith(" main")).split()[0], 16)
    rom = bytearray(0x10000)
    rom[0x4000:0x4000 + len(arm9)] = arm9
    rom[0x8000:0x8000 + len(arm7)] = arm7
    rom[0x00:0x12] = b"RICHEMU TESTRTST01"
    struct.pack_into("<4I", rom, 0x20, 0x4000, entry("ds9"), 0x02000100, len(arm9))
    struct.pack_into("<4I", rom, 0x30, 0x8000, entry("ds7"), 0x02380000, len(arm7))
    struct.pack_into("<2I", rom, 0x80, len(rom), 0x4000)
    struct.pack_into("<H", rom, 0x15E, crc16(rom[:0x15E]))
    return rom


PROGRAMS = {"Gba.gba": gba, "Ds.nds": ds}
for name, build in PROGRAMS.items():
    if sys.argv[1:] and name not in sys.argv[1:]:
        continue
    data = bytes(build())
    (OUT / name).write_bytes(data)
    print(name, len(data))
