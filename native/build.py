#!/usr/bin/env python3
"""Builds a RichEMU engine library from the pinned sources plus our patches.

usage: build.py ares|ppsspp|mgba|melonds|pcsx|ymir|flycast|dolphin|xemu|achievements [extra cmake options]
The submodule itself is never modified: a copy in build/ is patched and compiled.
"""
import hashlib, io, json, os, platform, shutil, subprocess, sys, urllib.request, zipfile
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


def download(address, checksum):
    data = urllib.request.urlopen(address).read()
    if hashlib.sha256(data).hexdigest() != checksum:
        sys.exit(f"{address} is not the file that was checked. Look at the new one, then change the number in build.py.")
    return data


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


# An empty, formatted Xbox disk made by the xemu project. It holds none of Microsoft's files.
XBOX_DISK = ("https://github.com/xemu-project/xemu-hdd-image/releases/latest/download/xbox_hdd.qcow2.zip",
             "d9f5a4c1224ff24cf9066067bda70cc8b9c874ea22b9c542eb2edbfc4621bb39")


def build_xemu(extra):
    """xemu is built with its own configure script, for Windows always from Linux with MinGW.

    Linux needs the packages libglib2.0-dev libepoxy-dev libvulkan-dev libxxhash-dev libsamplerate0-dev libpcap-dev libssl-dev ninja-build.
    For Windows, CROSSPREFIX names the MinGW tools, as in xemu's own build container.
    """
    source, out = stage("xemu"), ROOT / f"build/xemu-{RID}"
    ours = source / "ui/richemu"
    ours.mkdir(exist_ok=True)
    for file in [*(ROOT / "native/xemu").iterdir(), *(ROOT / "native/include").iterdir()]:
        if not (ours / file.name).exists() or (ours / file.name).read_bytes() != file.read_bytes():
            shutil.copyfile(file, ours / file.name)
    for name, text in (("XEMU_VERSION", "0.8.141"), ("XEMU_COMMIT", json.loads((source / ".richemu-stamp").read_text())["revision"].strip())):
        (source / name).write_text(text)
    out.mkdir(parents=True, exist_ok=True)
    if not (out / "build.ninja").exists():
        off = ("docs tools guest-agent gtk vnc tpm pa pipewire alsa sndio jack oss dbus-display spice libudev slirp curl libusb qom-cast-debug werror").split()
        target = [f"--cross-prefix={os.environ['CROSSPREFIX']}", "--static"] if RID.startswith("win") else ["-Db_staticpic=true"]
        run(source / "configure", "--target-list=i386-softmmu", "--extra-cflags=-DXBOX=1 -Wno-error" + os.environ.get("RICHEMU_CFLAGS", ""),
            *target, *[f"--disable-{name}" for name in off], *extra, cwd=out)
    file = "richemu_xemu.dll" if RID.startswith("win") else "librichemu_xemu.so"
    run("ninja", *(["-k0"] if os.environ.get("RICHEMU_KEEP_GOING") else []), f"-j{JOBS}", file, cwd=out)
    dist = publish(out, "richemu_xemu")
    if RID.startswith("win"):  # so that tools/crash_report.py can name the function that crashed
        prefix, names = os.environ.get("CROSSPREFIX", ""), ROOT / "build/native/symbols/richemu_xemu.txt"
        names.parent.mkdir(parents=True, exist_ok=True)
        header = subprocess.check_output([prefix + "objdump", "-p", str(dist / file)], text=True)
        base = next(line.split()[1] for line in header.splitlines() if line.startswith("ImageBase"))
        names.write_text(f"base {base}\n" + subprocess.check_output([prefix + "nm", "-n", str(dist / file)], text=True))
    run(os.environ.get("CROSSPREFIX", "") + "strip", dist / file)
    if not (dist / "resources/xemu/xbox_hdd.qcow2").exists():
        zipfile.ZipFile(io.BytesIO(download(*XBOX_DISK))).extract("xbox_hdd.qcow2", dist / "resources/xemu")


# Vita3K's ready-made FFmpeg. Its build would fetch this too, but unchecked, and it asks git for the address, which the copy of the sources lacks.
VITA_FFMPEG = "https://github.com/Vita3K/ffmpeg-core/releases/download/eaf918c/ffmpeg-{}-x64.zip"
VITA_FFMPEG_SUMS = {"windows": "a47ca1d2110712f15f79785439f1c97f5db56309bab88956458f549f0cd09c5c", "linux": "bb935f115a4bf324d6cbfc58183b4e0fd1c55bd29b42477db42357375ae24a95"}


def build_vita3k(extra):
    """Vita3K's own build, with native/vita3k/engine.cmake in place of its window. Needs OpenSSL, and GCC 14 or Visual Studio 2022."""
    source, out = stage("vita3k"), ROOT / f"build/vita3k-{RID}"
    ffmpeg, system = out / "external/ffmpeg.zip", "windows" if os.name == "nt" else "linux"
    if not ffmpeg.exists():
        ffmpeg.parent.mkdir(parents=True, exist_ok=True)
        ffmpeg.write_bytes(download(VITA_FFMPEG.format(system), VITA_FFMPEG_SUMS[system]))
    off = [f"-DSDL_{part}=OFF" for part in "VIDEO RENDER GPU TRAY DIALOG SHARED".split()]
    run("cmake", "-S", source, "-B", out, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release", "-DUSE_LTO=NEVER", "-DUSE_DISCORD_RICH_PRESENCE=OFF", "-DCMAKE_POSITION_INDEPENDENT_CODE=ON",
        f"-DRICHEMU_NATIVE_DIR={(ROOT / 'native').as_posix()}", "-DSDL_UNIX_CONSOLE_BUILD=ON", "-DSDL_STATIC=ON", *off, *extra)
    run("cmake", "--build", out, "--target", "richemu_vita3k", "--parallel", JOBS)
    dist = publish(out, "richemu_vita3k")
    shaders = dist / "resources/vita3k/shaders-builtin"
    shutil.rmtree(shaders, ignore_errors=True)
    shutil.copytree(source / "vita3k/shaders-builtin", shaders)
    (dist / "resources/vita3k/icons").mkdir(exist_ok=True)
    for trophy in ("bronze", "silver", "gold", "platinum"):
        shutil.copyfile(source / f"vita3k/icons/{trophy}.png", dist / f"resources/vita3k/icons/{trophy}.png")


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
    {"ares": build_ares, "ppsspp": build_ppsspp, "dolphin": build_dolphin, "xemu": build_xemu, "vita3k": build_vita3k, "achievements": build_achievements,
     "mgba": build_plain("mgba", "mgba"), "melonds": build_plain("melonds", "melonDS"),
     "pcsx": build_plain("pcsx", "pcsx_rearmed"), "ymir": build_plain("ymir", "ymir"),
     "flycast": build_plain("flycast", "flycast", patched=True)}[sys.argv[1]](sys.argv[2:])
