#!/usr/bin/env python3
"""Turns libretro-database .dat files into the small tables RichEMU ships.

usage: build_gamedata.py <folder with the metadat subfolders> [system ...]
Output rows: keys (CRCs, or serials for discs; space separated), name, region, developer, publisher, genre, date, players.
"""
import gzip, re, sys
from collections import defaultdict
from pathlib import Path

SYSTEMS = {
    "nes": "Nintendo - Nintendo Entertainment System", "snes": "Nintendo - Super Nintendo Entertainment System",
    "genesis": "Sega - Mega Drive - Genesis", "n64": "Nintendo - Nintendo 64", "psp": "Sony - PlayStation Portable",
    "gameboy": "Nintendo - Game Boy", "gameboycolor": "Nintendo - Game Boy Color", "gba": "Nintendo - Game Boy Advance", "ds": "Nintendo - Nintendo DS",
    "ps1": "Sony - PlayStation", "saturn": "Sega - Saturn", "dreamcast": "Sega - Dreamcast", "gamecube": "Nintendo - GameCube", "xbox": "Microsoft - Xbox",
    "vita": "Sony - PlayStation Vita", "ps2": "Sony - PlayStation 2", "ps3": "Sony - PlayStation 3",
}
FIELDS = {"developer": "developer", "publisher": "publisher", "genre": "genre",
          "releaseyear": "releaseyear", "releasemonth": "releasemonth", "maxusers": "users"}
source, target = Path(sys.argv[1]), Path(__file__).resolve().parent.parent / "data/games"


def blocks(path):
    if not path.exists():
        return
    for block in re.split(r"^game \($", path.read_text(encoding="utf-8", errors="replace"), flags=re.M)[1:]:
        yield block


def quoted(block, key):
    found = re.search(rf'^\s*{key} "([^"]*)"', block, flags=re.M)
    return found.group(1).strip() if found else ""


ADDED = re.compile(r"\([^()]*(DLC|Theme|Avatar|Unlock Key|Soundtrack|Update|Song Addons|Alternate Color)\b[^()]*\)|\(DLC")
# Discs are far too big to checksum, so they are found by the serial number that the disc itself carries.
DISCS = {"psp", "ps1", "saturn", "dreamcast", "gamecube", "xbox", "vita", "ps2", "ps3"}


def own_serials(short, block):
    """The serial numbers as the game files spell them."""
    found = re.findall(r'serial "([^"]+)"', block)
    if short == "ds":
        return {s for s in found if re.fullmatch(r"[A-Z0-9]{4}", s)}
    if short == "gamecube":
        return {m[1] for s in found if (m := re.search(r"DOL-([A-Z0-9]{4})", s))}
    if short in ("ps1", "vita", "ps2", "ps3"):
        return {m[1] + m[2] for s in found if (m := re.match(r"([A-Z]{4})-?(\d{5})", s.upper()))}
    if short == "xbox":
        return {m[1] + m[2] for s in found if (m := re.match(r"([A-Z0-9]{2})-?(\d{3})", s.upper()))}
    if short in ("saturn", "dreamcast"):
        return {re.sub(r"[^A-Z0-9]", "", s.upper()).removeprefix("MK") for s in found}
    return set()


def keys_of(block, psp):
    if psp:
        return {re.sub(r"[^A-Z0-9]", "", s.upper()) for s in re.findall(r'serial "([^"]+)"', block)}
    return {c.upper().zfill(8) for c in re.findall(r"\bcrc ([0-9A-Fa-f]{1,8})\b", block)}


for short, name in SYSTEMS.items():
    if sys.argv[2:] and short not in sys.argv[2:]:
        continue
    psp, games = short in DISCS, defaultdict(set)
    region = {}
    for folder in ("no-intro", "redump"):
        for block in blocks(source / folder / f"{name}.dat"):
            title = quoted(block, "name")
            games[title] |= (keys_of(block, psp) if short == "psp" or not psp else set()) | own_serials(short, block)
            region[title] = quoted(block, "region") or region.get(title, "")
    details = {}
    for folder, key in FIELDS.items():
        # PSP details are keyed by CRC like the rest, so find them through the game's own CRCs.
        details[key] = {}
        for block in blocks(source / folder / f"{name}.dat"):
            value = quoted(block, key) or (re.search(rf"^\s*{key} (\d+)", block, flags=re.M) or [None, ""])[1]
            for k in keys_of(block, False) | keys_of(block, True) | {quoted(block, "comment")}:
                details[key].setdefault(k, value)
    crcs = defaultdict(set)
    if psp:
        for folder in ("no-intro", "redump"):
            for block in blocks(source / folder / f"{name}.dat"):
                crcs[quoted(block, "name")] |= keys_of(block, False)
    rows = []
    for title, keys in games.items():
        keys.discard("")
        if not keys:
            continue
        find = lambda key: next((details[key][k] for k in [*sorted(keys | crcs[title]), title] if details[key].get(k)), "")
        year, month = find("releaseyear"), find("releasemonth")
        date = f"{year}-{int(month):02}" if year and month.isdigit() else year
        row = [" ".join(sorted(keys)), title, region[title], find("developer"), find("publisher"), find("genre"), date, find("users")]
        rows.append("\t".join(f.replace("\t", " ").replace("\n", " ") for f in row))
    target.mkdir(parents=True, exist_ok=True)
    with open(target / f"{short}.tsv.gz", "wb") as raw, gzip.GzipFile(fileobj=raw, mode="wb", mtime=0, filename="") as out:
        # Regional releases can share a serial number, and the app uses the first one listed.
        def rank(row):
            title, region = row.split("\t")[1:3]
            where = 0 if "USA" in region else 1 if "Europe" in region or "World" in region else 2 if "Japan" in region else 3
            return (bool(re.search(r"\((Demo|Beta|Proto|Sample|Kiosk)", title)), where, title) if short in DISCS - {"psp"} or short == "ds" else row
        if short == "vita":  # its list is mostly things to add to a game, under the game's own number
            rows = [r for r in rows if not ADDED.search(r.split("\t")[1])]
        rows.sort(key=rank)
        out.write(("\n".join(rows) + "\n").encode())
    have = sum(1 for r in rows if r.split("\t")[4])
    print(f"{short}: {len(rows)} games, {have} with publisher")
