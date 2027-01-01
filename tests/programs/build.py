#!/usr/bin/env python3
"""Builds the test games in this folder into tests/RichEmu.Tests/Programs. Only needed after changing one.

On Ubuntu: apt install gcc-arm-none-eabi gcc-mipsel-linux-gnu gcc-sh4-linux-gnu gcc-powerpc-linux-gnu mame-tools
"""
import struct, subprocess, sys, tempfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "native/ymir/bios"))
from build import compile as saturn_program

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


def xbox_bios():
    """Takes the place of the console's BIOS. Nothing in the disc image runs; the program only reads from it."""
    code = compile("x86_64-linux-gnu", "xbox", ["xbox.c"], 0x100000, "-m32", "-march=pentium3", "-mno-sse", "-mno-mmx", "-fno-pic", "-no-pie", "-fno-stack-protector", "-fcf-protection=none", "-fno-asynchronous-unwind-tables", "-Wl,--defsym=_start=main")
    boot = TEMP / "xboot"
    subprocess.run(["x86_64-linux-gnu-as", "--32", HERE / "xbox.s", "-o", f"{boot}.o"], check=True)
    subprocess.run(["x86_64-linux-gnu-objcopy", "-O", "binary", "-j", ".boot", f"{boot}.o", f"{boot}.bin"], check=True)
    return code.ljust(0x3FF00, b"\xff") + Path(f"{boot}.bin").read_bytes()


def xbox(drawing):
    """A disc as extract-xiso makes them, with a default.xbe that only says which game it is."""
    sectors = [bytes(2048)] * 40
    mark = b"MICROSOFT*XBOX*MEDIA"
    sectors[32] = (mark + struct.pack("<2I", 35, 2048) + bytes(2048 - 48 + 0)).ljust(2048 - 20, b"\0")[:2048 - 20] + mark
    sectors[33] = drawing.ljust(2048, b"\0")
    name = b"default.xbe"
    sectors[35] = (struct.pack("<2H2I2B", 0, 0, 36, 4096, 0x80, len(name)) + name).ljust(2048, b"\xff")
    head = bytearray(4096)
    head[0:4] = b"XBEH"
    struct.pack_into("<I", head, 0x104, 0x10000)
    struct.pack_into("<I", head, 0x118, 0x10000 + 0x200)
    struct.pack_into("<3I", head, 0x200, 0x1D0, 0, 0x52540001)
    title = "RICHEMU TEST".encode("utf-16-le")
    head[0x20C:0x20C + len(title)] = title
    sectors[36], sectors[37] = bytes(head[:2048]), bytes(head[2048:])
    return b"".join(sectors)


def saturn_bios():
    """Only its used beginning; the tests fill it up to the size of a real BIOS."""
    return saturn_program(HERE / "saturn.c", 0, "-DBIOS")


def saturn():
    boot = (b"SEGA SEGASATURN " + b"SEGA ENTERPRISES" + b"T-00000G  V1.000" + b"20260101CD-1/1  " + b"JTUE      ".ljust(16) + b"J".ljust(16) + b"RICHEMU TEST".ljust(112)).ljust(0xE0, b"\0")
    boot += struct.pack(">8I", 0x1000, 0, 0x06002000, 0x06001000, 0x06004000, 0, 0, 0)
    boot = boot.ljust(0xE00, b"\0") + bytes.fromhex("D001402B00090009") + struct.pack(">I", 0x06004000)  # jumps there
    return b"".join(iso([(b"0.BIN;1", saturn_program(HERE / "saturn.c", 0x06004000))], b"SEGA SEGASATURN", b"RICHEMU", boot=boot))


def dreamcast():
    code = compile("sh4-linux-gnu", "dreamcast", ["dreamcast.c"], 0x8C010000, "-m4-nofpu", "-fno-pic", "-fno-stack-protector", "-e", "_start")
    form = (b"SEGA SEGAKATANA SEGA ENTERPRISES" + b"0000 GD-ROM1/1  " + b"JUE     E000F10 " + b"T-00000N  V1.000" + b"20260101".ljust(16)
            + b"1ST_READ.BIN".ljust(16) + b"RICHEMU".ljust(16) + b"RICHEMU TEST".ljust(128)).ljust(0x300, b"\0")
    form += struct.pack("<4HI", 0xD001, 0x402B, 0x0009, 0x0009, 0x8C010000)  # jump to the program
    folder = TEMP / "dreamcast"
    folder.mkdir()
    data = raw(iso([(b"1ST_READ.BIN;1", code)], b"SEGA SEGAKATANA", b"RICHEMU", 45000, form.ljust(16 * 2048, b"\0")), 1, 45150)
    for name, content in {"track01.bin": raw([bytes(2048)] * 300, 1), "track02.raw": bytes(300 * 2352), "track03.bin": data.ljust(300 * 2352, b"\0")}.items():
        (folder / name).write_bytes(content)
    (folder / "disc.gdi").write_text("3\n1 0 4 2352 track01.bin 0\n2 450 0 2352 track02.raw 0\n3 45000 4 2352 track03.bin 0\n")
    subprocess.run(["chdman", "createcd", "-i", folder / "disc.gdi", "-o", folder / "disc.chd"], check=True, stdout=subprocess.DEVNULL)
    return (folder / "disc.chd").read_bytes()


def gamecube():
    flags = "-mcpu=750", "-msoft-float", "-fno-pic", "-mno-sdata", "-fno-stack-protector", "-fno-asynchronous-unwind-tables", "-e", "_start"
    padded = lambda data: data + bytes(-len(data) % 32)
    code = padded(compile("powerpc-linux-gnu", "gamecube", ["gamecube.c"], 0x80010000, *flags))
    loader = padded(compile("powerpc-linux-gnu", "gamecube-loader", ["gamecube-loader.c"], 0x81200000, f"-DSIZE={len(code)}", *flags))
    disc = bytearray(0x4000)
    disc[0:6] = b"GZZE01"
    disc[0x1C:0x20] = bytes.fromhex("C2339F3D")
    disc[0x20:0x2C] = b"RICHEMU TEST"
    struct.pack_into(">4I", disc, 0x420, 0x4000 - 0x100, 0x3E00, 32, 32)  # program, list of files
    struct.pack_into(">I", disc, 0x458, 1)  # America
    disc[0x2440:0x244A] = b"2026/01/01"
    struct.pack_into(">3I", disc, 0x2450, 0x81200000, len(loader), 0)
    disc[0x2460:0x2460 + len(loader)] = loader
    struct.pack_into(">3I", disc, 0x3E00, 0x01000000, 0, 1)
    header = 0x3F00  # the program's own header, which says where its one part goes
    struct.pack_into(">I", disc, header, 0x100)
    struct.pack_into(">I", disc, header + 0x48, 0x80010000)
    struct.pack_into(">I", disc, header + 0x90, len(code))
    struct.pack_into(">I", disc, header + 0xE0, 0x80010000)
    return disc + code


PROGRAMS = {"XboxBios.bin": xbox_bios, "Xbox.iso": lambda: xbox(b"CPU "), "XboxGpu.iso": lambda: xbox(b"GPU "), "GameCube.iso": gamecube, "Dreamcast.chd": dreamcast, "SaturnBios.bin": saturn_bios, "Saturn.iso": saturn, "Ps1.bin": ps1, "Gba.gba": gba, "Ds.nds": ds}
for name, build in PROGRAMS.items():
    if sys.argv[1:] and name not in sys.argv[1:]:
        continue
    data = bytes(build())
    (OUT / name).write_bytes(data)
    print(name, len(data))
