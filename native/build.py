#!/usr/bin/env python3
"""Builds a RichEMU engine library from the pinned sources plus our patches.

usage: build.py ares [extra cmake options]
The submodule itself is never modified: a copy in build/ is patched and compiled.
"""
import os, platform, shutil, subprocess, sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
RID = {"Darwin": "osx-arm64", "Windows": "win-x64"}[platform.system()]


def run(*args, **kw):
    print("+", *args, flush=True)
    subprocess.run([str(a) for a in args], check=True, **kw)


def stage(name):
    """Copy the sources and apply native/patches/<name>*.patch, only when either changed."""
    source, target = ROOT / "third_party" / name, ROOT / "build" / f"{name}-src"
    patches = sorted((ROOT / "native/patches").glob(f"{name}*.patch"))
    revision = subprocess.check_output(["git", "-C", str(source), "rev-parse", "HEAD"], text=True)
    stamp = revision + "".join(p.read_text(encoding="utf-8") for p in patches)
    marker = target / ".richemu-stamp"
    if marker.exists() and marker.read_text(encoding="utf-8") == stamp:
        return target
    if target.exists():
        shutil.rmtree(target)
    shutil.copytree(source, target, ignore=shutil.ignore_patterns(".git"), symlinks=True)
    for patch in patches:
        run("git", "apply", "--whitespace=nowarn", f"--directory=build/{name}-src", patch, cwd=ROOT)
    marker.write_text(stamp, encoding="utf-8")
    return target


def build_ares(extra):
    source, out = stage("ares"), ROOT / "build/ares"
    run("cmake", "-S", source, "-B", out, "-DCMAKE_BUILD_TYPE=Release", "-DARES_CORES=fc;sfc;md;n64",
        "-DARES_BUILD_LOCAL=OFF", "-DARES_ENABLE_CHD=OFF", "-DCMAKE_POSITION_INDEPENDENT_CODE=ON",
        f"-DRICHEMU_NATIVE_DIR={(ROOT / 'native').as_posix()}", *extra)
    run("cmake", "--build", out, "--config", "Release", "--target", "richemu_ares",
        "--parallel", str(os.cpu_count() or 4))
    dist = ROOT / "build/native" / RID
    dist.mkdir(parents=True, exist_ok=True)
    pattern = "richemu_ares.dll" if RID.startswith("win") else "librichemu_ares.dylib"
    shutil.copy2(next(p for p in out.rglob(pattern) if p.is_file()), dist)
    shutil.copytree(source / "mia/Database", dist / "resources/Database", dirs_exist_ok=True)
    print("built", dist / pattern)


if __name__ == "__main__":
    {"ares": build_ares}[sys.argv[1]](sys.argv[2:])
