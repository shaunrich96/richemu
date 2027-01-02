#!/usr/bin/env python3
"""Builds a RichEMU engine library from the pinned sources plus our patches.

usage: build.py ares|ppsspp|mgba|melonds|pcsx|ymir|flycast|dolphin|achievements [extra cmake options]
The submodule itself is never modified: a copy in build/ is patched and compiled.
"""
import json, os, platform, shutil, subprocess, sys
from pathlib import Path

# RICHEMU_TARGET=Windows on Linux cross-compiles with MinGW (also pass the toolchain options below).
ROOT = Path(__file__).resolve().parent.parent
RID = {"Darwin": "osx-arm64", "Windows": "win-x64", "Linux": "linux-x64"}[os.environ.get("RICHEMU_TARGET") or platform.system()]

def jobs():
    """Leave two cores free, and allow about 2.5 GB of memory per compiler."""
    cores = max(1, (os.cpu_count() or 4) - 2)
    try:
        memory = os.sysconf("SC_PAGE_SIZE") * os.sysconf("SC_PHYS_PAGES")
    except (AttributeError, ValueError, OSError):
        return str(cores)
    return str(max(1, min(cores, int(memory / 2.5e9))))


JOBS = os.environ.get("RICHEMU_JOBS") or jobs()
# Whole-program optimization is slow to link; release builds set RICHEMU_RELEASE=1.
IPO = "ON" if os.environ.get("RICHEMU_RELEASE") == "1" else "OFF"


def run(*args, **kw):
    print("+", *args, flush=True)
    subprocess.run([str(a) for a in args], check=True, **kw)


def stage(name):
    """Copy the sources and apply native/patches/<name>*.patch.

    Only files whose content differs are rewritten, so a changed patch recompiles little.
    """
    source, target = ROOT / "third_party" / name, ROOT / "build" / f"{name}-src"
    patches = sorted((ROOT / "native/patches").glob(f"{name}*.patch"))
    revision = subprocess.check_output(["git", "-C", str(source), "rev-parse", "HEAD"], text=True)
    texts = [p.read_text(encoding="utf-8") for p in patches]
    marker = target / ".richemu-stamp"
    try:
        old = json.loads(marker.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        old = {}
    patched = sorted({line[6:] for t in texts for line in t.splitlines() if line.startswith("+++ b/")})
    if old.get("revision") != revision:
        if target.exists():
            shutil.rmtree(target)
        shutil.copytree(source, target, ignore=shutil.ignore_patterns(".git"), symlinks=True)
    elif old.get("patches") == texts:
        return target
    before = {}
    for name_ in set(patched) | set(old.get("patched", [])):
        file = target / name_
        before[file] = (file.read_bytes(), file.stat())
        shutil.copyfile(source / name_, file)
    for patch in patches:
        run("git", "apply", "--whitespace=nowarn", f"--directory=build/{name}-src", patch, cwd=ROOT)
    for file, (content, info) in before.items():
        if file.read_bytes() == content:
            os.utime(file, ns=(info.st_atime_ns, info.st_mtime_ns))
    marker.write_text(json.dumps({"revision": revision, "patches": texts, "patched": patched}), encoding="utf-8")
    return target


def build_ares(extra):
    source, out = stage("ares"), ROOT / "build/ares"
    # macOS has no Vulkan of its own; N64 needs MoltenVK from ares' dependency bundle.
    vulkan = ROOT / ".tools/ares-deps/ares-deps-macos-universal"
    if vulkan.exists():
        extra = [f"-DCMAKE_PREFIX_PATH={vulkan}", *extra]
    run("cmake", "-S", source, "-B", out, "-DCMAKE_BUILD_TYPE=Release", "-DARES_CORES=fc;sfc;md;n64",
        "-DARES_BUILD_LOCAL=OFF", "-DARES_SKIP_DEPS=ON", f"-DENABLE_IPO={IPO}", "-DARES_ENABLE_CHD=OFF", "-DCMAKE_POSITION_INDEPENDENT_CODE=ON",
        f"-DRICHEMU_NATIVE_DIR={(ROOT / 'native').as_posix()}", *extra)
    run("cmake", "--build", out, "--config", "Release", "--target", "richemu_ares",
        "--parallel", JOBS)
    dist = publish(out, "richemu_ares")
    if RID.startswith("osx") and vulkan.exists():
        shutil.copy2(vulkan / "lib/libMoltenVK.dylib", dist)
        run("clang", "-O1", ROOT / "native/smoke.c", dist / "librichemu_ares.dylib", f"-Wl,-rpath,{dist}", "-o", ROOT / "build/smoke")
    shutil.copytree(source / "mia/Database", dist / "resources/Database", dirs_exist_ok=True)


def publish(out, name):
    """Put the finished library where the app and the tests look for it."""
    dist = ROOT / "build/native" / RID
    dist.mkdir(parents=True, exist_ok=True)
    file = f"{name}.dll" if RID.startswith("win") else f"lib{name}.dylib" if RID.startswith("osx") else f"lib{name}.so"
    shutil.copy2(next(p for p in out.rglob(file) if p.is_file()), dist)
    print("built", dist / file)
    return dist


def build_ppsspp(extra):
    source, out = stage("ppsspp"), ROOT / "build/ppsspp"
    run("cmake", "-S", source, "-B", out, "-DCMAKE_BUILD_TYPE=Release", "-DCMAKE_POSITION_INDEPENDENT_CODE=ON",
        "-DHEADLESS=OFF", "-DHEADLESS_CROSS=ON", "-DUNITTEST=OFF", "-DATLAS_TOOL=OFF", "-DUSE_DISCORD=OFF",
        "-DUSE_SYSTEM_LIBPNG=OFF", f"-DRICHEMU_NATIVE_DIR={(ROOT / 'native').as_posix()}", *extra)
    run("cmake", "--build", out, "--config", "Release", "--target", "richemu_ppsspp", "--parallel", JOBS)
    dist = publish(out, "richemu_ppsspp")
    skip = shutil.ignore_patterns("debugger", "ui_images", "upload", "themes", "compatvr.ini", "gamecontrollerdb.txt", "*.wav")
    shutil.copytree(source / "assets", dist / "resources/ppsspp", dirs_exist_ok=True, ignore=skip)


def build_dolphin(extra):
    source, out = stage("dolphin"), ROOT / f"build/dolphin-{RID}"
    off = ("ENABLE_QT ENABLE_TESTS ENABLE_CLI_TOOL ENABLE_LLVM ENABLE_CUBEB ENABLE_SDL ENABLE_X11 ENABLE_EGL ENABLE_ANALYTICS ENABLE_AUTOUPDATE ENABLE_HWDB ENABLE_EVDEV "
           "ENABLE_ALSA ENABLE_PULSEAUDIO ENABLE_BLUEZ ENCODE_FRAMEDUMPS USE_UPNP USE_MGBA USE_DISCORD_PRESENCE USE_RETRO_ACHIEVEMENTS USE_SYSTEM_LIBS").split()
    run("cmake", "-S", source, "-B", out, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release", "-DCMAKE_POSITION_INDEPENDENT_CODE=ON", *[f"-D{name}=OFF" for name in off],
        f"-DRICHEMU_NATIVE_DIR={(ROOT / 'native').as_posix()}", *extra)
    run("cmake", "--build", out, "--target", "richemu_dolphin", "--parallel", JOBS)
    dist = publish(out, "richemu_dolphin")
    skip = shutil.ignore_patterns("Themes", "Wii", "Profiles", "Resources", "Load", "Maps", "DolphinLicense*", "*.dff")
    shutil.copytree(source / "Data/Sys", dist / "resources/dolphin", dirs_exist_ok=True, ignore=skip)


def build_plain(name, folder, patched=False):
    """Engines that native/<name>/CMakeLists.txt knows how to build."""
    def build(extra):
        source = stage(folder) if patched else ROOT / "third_party" / folder
        out = ROOT / f"build/{name}-{RID}"
        run("cmake", "-S", ROOT / "native" / name, "-B", out, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release",
            f"-DRICHEMU_ENGINE_SOURCE={source.as_posix()}", *extra)
        run("cmake", "--build", out, "--target", f"richemu_{name}", "--parallel", JOBS)
        publish(out, f"richemu_{name}")
    return build


def build_achievements(extra):
    out = ROOT / "build/achievements"
    run("cmake", "-S", ROOT / "native/achievements", "-B", out, "-DCMAKE_BUILD_TYPE=Release", *extra)
    run("cmake", "--build", out, "--config", "Release", "--parallel", JOBS)
    publish(out, "richemu_achievements")


if __name__ == "__main__":
    {"ares": build_ares, "ppsspp": build_ppsspp, "dolphin": build_dolphin, "achievements": build_achievements,
     "mgba": build_plain("mgba", "mgba"), "melonds": build_plain("melonds", "melonDS"),
     "pcsx": build_plain("pcsx", "pcsx_rearmed"), "ymir": build_plain("ymir", "ymir"),
     "flycast": build_plain("flycast", "flycast", patched=True)}[sys.argv[1]](sys.argv[2:])
