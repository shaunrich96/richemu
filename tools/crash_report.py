"""Says where a Windows program crashed, from its memory dump: python crash_report.py <folder with .dmp files> <folder with symbols>

The symbols are text files named after the library (richemu_xemu.txt), made by `nm -n` before the library was stripped.
The stack is searched for addresses inside the libraries, so a few of the lines can be leftovers of earlier calls.
"""
import bisect
import struct
import sys
from pathlib import Path


def symbols(folder):
    tables = {}
    for file in Path(folder).glob("*.txt"):
        rows = [line.split(maxsplit=2) for line in file.read_text(errors="replace").splitlines()]
        rows = [(int(r[0], 16), r[2]) for r in rows if len(r) == 3 and r[1] in "Tt"]
        base = next((int(line.split()[1], 16) for line in file.read_text(errors="replace").splitlines() if line.startswith("base ")), 0)
        tables[file.stem.lower()] = ([a - base for a, _ in rows], [n for _, n in rows])
    return tables


def report(dump, tables):
    data = dump.read_bytes()
    u32, u64 = (lambda at: struct.unpack_from("<I", data, at)[0]), (lambda at: struct.unpack_from("<Q", data, at)[0])
    streams = {u32(u32(12) + n * 12): u32(u32(12) + n * 12 + 8) for n in range(u32(8))}
    modules = []
    for n in range(u32(streams[4])):
        at = streams[4] + 4 + n * 108
        name = u32(at + 20)
        modules.append((u64(at), u32(at + 8), data[name + 4:name + 4 + u32(name)].decode("utf-16-le").split("\\")[-1]))

    def where(address):
        for base, size, name in modules:
            if base <= address < base + size:
                offset, text = address - base, f"{name}+{address - base:#x}"
                starts, names = tables.get(Path(name).stem.lower(), ([], []))
                n = bisect.bisect_right(starts, offset) - 1
                return text + (f"  {names[n]}+{offset - starts[n]:#x}" if n >= 0 else "")
        return None

    print(f"== {dump.name}")
    if 6 not in streams:
        return print("The dump names no exception.")
    at = streams[6]
    thread, code, address, count = u32(at), u32(at + 8), u64(at + 24), u32(at + 32)
    context = u32(at + 8 + 152 + 4)
    rsp, rip = u64(context + 0x98), u64(context + 0xF8)
    print(f"Exception {code:#x} at {address:#x} {where(address)}, details {[hex(u64(at + 40 + 8 * n)) for n in range(min(count, 15))]}")
    print(f"Thread {thread}, running {rip:#x} {where(rip)}, stack at {rsp:#x}")
    for n in range(u32(streams[3])):
        entry = streams[3] + 4 + n * 48
        if u32(entry) != thread:
            continue
        start, size, rva = u64(entry + 24), u32(entry + 32), u32(entry + 36)
        print(f"Saved stack {start:#x} to {start + size:#x} ({size} bytes)")
        shown = 0
        for offset in range(max(0, rsp - start) & ~7, size - 7, 8):
            place = where(u64(rva + offset))
            if place and shown < 80:
                shown += 1
                print(f"  {start + offset:#x}  {place}")


if __name__ == "__main__":
    known = symbols(sys.argv[2])
    for found in sorted(Path(sys.argv[1]).rglob("*.dmp")):
        report(found, known)
