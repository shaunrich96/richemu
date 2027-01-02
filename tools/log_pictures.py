"""Takes the pictures out of a job log of the Android checks. usage: log_pictures.py <log> <folder>"""
import base64, pathlib, re, sys
folder = pathlib.Path(sys.argv[2]); folder.mkdir(parents=True, exist_ok=True)
for name, data in re.findall(r"^\S+ picture (\S+) ([A-Za-z0-9+/=]+)$", pathlib.Path(sys.argv[1]).read_text(encoding="utf-8", errors="replace"), re.M):
    (folder / f"{pathlib.Path(name).name}.jpg").write_bytes(base64.b64decode(data)); print(name)
