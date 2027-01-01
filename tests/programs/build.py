#!/usr/bin/env python3
"""Builds the test games in this folder into tests/RichEmu.Tests/Programs. Only needed after changing one.

On Ubuntu: apt install gcc-arm-none-eabi gcc-mipsel-linux-gnu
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


def symbol(prefix, name, wanted):
    lines = subprocess.check_output([f"{prefix}-nm", TEMP / f"{name}.elf"], text=True).splitlines()
    return int(next(line for line in lines if line.endswith(f" {wanted}")).split()[0], 16)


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
    entry = lambda name: symbol("arm-none-eabi", name, "main")
    rom = bytearray(0x10000)
    rom[0x4000:0x4000 + len(arm9)] = arm9
    rom[0x8000:0x8000 + len(arm7)] = arm7
    rom[0x00:0x12] = b"RICHEMU TESTRTST01"
    struct.pack_into("<4I", rom, 0x20, 0x4000, entry("ds9"), 0x02000100, len(arm9))
    struct.pack_into("<4I", rom, 0x30, 0x8000, entry("ds7"), 0x02380000, len(arm7))
    struct.pack_into("<2I", rom, 0x80, len(rom), 0x4000)
    struct.pack_into("<H", rom, 0x15E, crc16(rom[:0x15E]))
    return rom


def iso(files, system, volume, first=0, boot=b""):
    """A minimal ISO 9660 image; files are (name, contents) pairs in the root folder."""
    both = lambda value, size: value.to_bytes(size, "little") + value.to_bytes(size, "big")
    def record(name, sector, size, folder=False):
        body = bytes([0]) + both(sector, 4) + both(size, 4) + bytes(7) + bytes([2 if folder else 0, 0, 0]) + both(1, 2) + bytes([len(name)]) + name
        body += bytes(len(body) + 1 & 1)
        return bytes([len(body) + 1]) + body
    sectors = {i: boot[i * 2048:(i + 1) * 2048] for i in range(-(-len(boot) // 2048))}
    place, listing = 21, b""
    for name, data in files:
        listing += record(name, first + place, len(data))
        for offset in range(0, len(data), 2048):
            sectors[place] = data[offset:offset + 2048]
            place += 1
    root = lambda name: record(name, first + 20, 2048, True)
    sectors[20] = root(b"\0") + root(b"\1") + listing
    table = bytes([1, 0]) + (first + 20).to_bytes(4, "little") + bytes([1, 0, 0, 0])
    sectors[18] = table
    sectors[16] = (b"\1CD001\1\0" + system.ljust(32) + volume.ljust(32) + bytes(8) + both(place, 4) + bytes(32) + both(1, 2) + both(1, 2) + both(2048, 2)
                   + both(len(table), 4) + (first + 18).to_bytes(4, "little") + bytes(4) + bytes(8) + root(b"\0")).ljust(881, b" ") + b"\1"
    sectors[17] = b"\xffCD001\1"
    return [sectors.get(i, b"").ljust(2048, b"\0") for i in range(place)]


def raw(sectors, mode, first=150):
    """Whole 2352-byte sectors, as in a .bin file."""
    bcd = lambda value: value // 10 << 4 | value % 10
    result = b""
    for i, data in enumerate(sectors, first):
        result += b"\0" + b"\xff" * 10 + b"\0" + bytes([bcd(i // 4500), bcd(i // 75 % 60), bcd(i % 75), mode])
        result += (bytes([0, 0, 8, 0] * 2) if mode == 2 else b"") + data
        result = result.ljust((i - first + 1) * 2352, b"\0")
    return result


def ps1():
    code = compile("mipsel-linux-gnu", "ps1", ["ps1.c"], 0x80010000, "-march=r3000", "-mabi=32", "-msoft-float", "-mno-abicalls", "-fno-pic", "-G0", "-ffunction-sections", "-e", "main")
    code = code.ljust(-(-len(code) // 2048) * 2048, b"\0")
    entry = symbol("mipsel-linux-gnu", "ps1", "main")
    header = b"PS-X EXE" + bytes(8) + struct.pack("<8I", entry, 0, 0x80010000, len(code), 0, 0, 0, 0) + struct.pack("<2I", 0x801FFF00, 0)
    license = b"          Licensed  by          Sony Computer Entertainment Amer  ica "
    return raw(iso([(b"SYSTEM.CNF;1", b"BOOT = cdrom:\\RICH_000.01;1\r\nTCB = 4\r\nEVENT = 10\r\nSTACK = 801FFF00\r\n"), (b"RICH_000.01;1", header.ljust(2048, b"\0") + code)],
                   b"PLAYSTATION", b"RICHEMU", boot=bytes(4 * 2048) + license), 2)


PROGRAMS = {"Ps1.bin": ps1, "Gba.gba": gba, "Ds.nds": ds}
for name, build in PROGRAMS.items():
    if sys.argv[1:] and name not in sys.argv[1:]:
        continue
    data = bytes(build())
    (OUT / name).write_bytes(data)
    print(name, len(data))
