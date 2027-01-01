#!/usr/bin/env python3
"""Turns libretro-database .dat files into the small tables RichEMU ships.

usage: build_gamedata.py <folder with the metadat subfolders>
Output rows: keys (CRCs, or serials for PSP; space separated), name, region, developer, publisher, genre, date, players.
"""
import gzip, re, sys
from collections import defaultdict
from pathlib import Path

SYSTEMS = {
    "nes": "Nintendo - Nintendo Entertainment System", "snes": "Nintendo - Super Nintendo Entertainment System",
    "genesis": "Sega - Mega Drive - Genesis", "n64": "Nintendo - Nintendo 64", "psp": "Sony - PlayStation Portable",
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


def keys_of(block, psp):
    if psp:
        return {re.sub(r"[^A-Z0-9]", "", s.upper()) for s in re.findall(r'serial "([^"]+)"', block)}
    return {c.upper().zfill(8) for c in re.findall(r"\bcrc ([0-9A-Fa-f]{1,8})\b", block)}


for short, name in SYSTEMS.items():
    psp, games = short == "psp", defaultdict(set)
    region = {}
    for folder in ("no-intro", "redump"):
        for block in blocks(source / folder / f"{name}.dat"):
            title = quoted(block, "name")
            games[title] |= keys_of(block, psp)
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
        out.write(("\n".join(sorted(rows)) + "\n").encode())
    have = sum(1 for r in rows if r.split("\t")[4])
    print(f"{short}: {len(rows)} games, {have} with publisher")
