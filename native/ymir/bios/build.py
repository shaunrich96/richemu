#!/usr/bin/env python3
"""Turns bios.c into ../bios.inc, which the engine includes. Only needed after changing it. On Ubuntu: apt install gcc-sh4-linux-gnu"""
import subprocess, tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent


def compile(source, address, *flags):
    """Returns a Saturn program as it should sit in memory from the given address. It can't have variables with a value to begin with."""
    temp = Path(tempfile.mkdtemp())
    text, program, linked, raw, script = (temp / name for name in ("a.s", "a.o", "a.elf", "a.bin", "a.ld"))
    tool = "sh4-linux-gnu-"
    # Ubuntu's compiler is for a newer CPU of the family; the assembler stops at any instruction that the Saturn's lacks.
    subprocess.run([tool + "gcc", "-mb", "-m4-nofpu", "-Os", "-Wall", "-Wextra", "-ffreestanding", "-fno-builtin", "-fno-pic", "-fno-stack-protector",
                    "-fno-asynchronous-unwind-tables", "-fno-delete-null-pointer-checks", "-fno-strict-aliasing", *flags, "-S", source, "-o", text], check=True)
    subprocess.run([tool + "as", "-big", "-isa=sh2", text, "-o", program], check=True)
    script.write_text("OUTPUT_FORMAT(elf32-shbig-linux) SECTIONS { . = %#x; .all : { *(.start) *(.text*) *(.rodata*) } .bad : { *(.data*) *(.bss*) *(COMMON) } "
                      "/DISCARD/ : { *(*) } } ASSERT(SIZEOF(.bad) == 0, \"no variables, please\")" % address)
    subprocess.run([tool + "ld", "-T", script, program, "-o", linked], check=True)
    subprocess.run([tool + "objcopy", "-O", "binary", "-j", ".all", linked, raw], check=True)
    return raw.read_bytes()


if __name__ == "__main__":
    data = compile(HERE / "bios.c", 0)
    lines = [",".join(map(str, data[i:i + 32])) + "," for i in range(0, len(data), 32)]
    (HERE.parent / "bios.inc").write_text("// Made from bios/bios.c by bios/build.py.\n" + "\n".join(lines) + "\n", newline="\n")
    print(len(data), "bytes")
