#!/usr/bin/env python3
"""Builds a RichEMU engine library from the pinned sources plus our patches.

usage: build.py ares|ppsspp|mgba|melonds|pcsx|ymir|flycast|dolphin|xemu|vita3k|pcsx2|rpcs3|achievements [extra cmake options]
The submodule itself is never modified: a copy in build/ is patched and compiled.
"""
import hashlib, io, json, os, platform, shutil, subprocess, sys, tarfile, urllib.request, zipfile
from pathlib import Path

# RICHEMU_TARGET=Windows on Linux cross-compiles with MinGW (also pass the toolchain options below).
ROOT = Path(__file__).resolve().parent.parent
# RICHEMU_TARGET=Android builds with Google's NDK (ANDROID_NDK_HOME) for the kind of processor in RICHEMU_ABI.
TARGET = os.environ.get("RICHEMU_TARGET") or platform.system()
ANDROID = TARGET == "Android"
ABI = os.environ.get("RICHEMU_ABI", "arm64-v8a")
RID = {"arm64-v8a": "android-arm64", "x86_64": "android-x64"}[ABI] if ANDROID else {"Darwin": "osx-arm64", "Windows": "win-x64", "Linux": "linux-x64"}[TARGET]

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


def android_options():
    ndk = Path(os.environ["ANDROID_NDK_HOME"])
    launcher = [f"-DCMAKE_{language}_COMPILER_LAUNCHER=ccache" for language in ("C", "CXX")] if shutil.which("ccache") else []
    # Newer devices have memory pages of 16 KB, which libraries must be laid out for.
    return ["-G", "Ninja", f"-DCMAKE_TOOLCHAIN_FILE={ndk / 'build/cmake/android.toolchain.cmake'}", f"-DANDROID_ABI={ABI}", "-DANDROID_PLATFORM=android-28",
            "-DANDROID_STL=c++_static", "-DANDROID_SUPPORT_FLEXIBLE_PAGE_SIZES=ON", "-DCMAKE_SHARED_LINKER_FLAGS=-Wl,-z,max-page-size=16384", *launcher]


def build_folder(name):
    """Where an engine is compiled. Android has several kinds of processor, which must not share one."""
    return ROOT / f"build/{name}{'-' + RID if ANDROID else ''}"


def run(*args, **kw):
    if ANDROID and args[:2] == ("cmake", "--build"):
        args += ("--", "-k", "0")  # every mistake at once: nobody builds this on their own computer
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
    source, out = stage("ares"), build_folder("ares")
    # macOS has no Vulkan of its own; N64 needs MoltenVK from ares' dependency bundle.
    vulkan = ROOT / ".tools/ares-deps/ares-deps-macos-universal"
    if vulkan.exists():
        extra = [f"-DCMAKE_PREFIX_PATH={vulkan}", *extra]
    options = ["-DCMAKE_BUILD_TYPE=Release", "-DARES_CORES=fc;sfc;md;n64", "-DARES_BUILD_LOCAL=OFF", "-DARES_SKIP_DEPS=ON", f"-DENABLE_IPO={IPO}", "-DARES_ENABLE_CHD=OFF",
               "-DCMAKE_POSITION_INDEPENDENT_CODE=ON", f"-DRICHEMU_NATIVE_DIR={(ROOT / 'native').as_posix()}"]
    if ANDROID:
        # A program that runs during the build has to be made for this computer first. ares looks for it in this folder.
        tools = source / "build_native"
        run("cmake", "-S", source, "-B", tools, "-G", "Ninja", "-DCMAKE_C_COMPILER=clang", "-DCMAKE_CXX_COMPILER=clang++", *options)
        run("cmake", "--build", tools, "--target", "sourcery", "--parallel", JOBS)
        options.append("-DCMAKE_FIND_PACKAGE_TARGETS_GLOBAL=ON")
    run("cmake", "-S", source, "-B", out, *options, *extra)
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
    if ANDROID:  # the NDK always puts debug information in
        run(next(Path(os.environ["ANDROID_NDK_HOME"]).glob("toolchains/llvm/prebuilt/*/bin/llvm-strip")), "--strip-unneeded", dist / file)
    print("built", dist / file)
    return dist


def build_ppsspp(extra):
    source, out = stage("ppsspp"), build_folder("ppsspp")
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


# What PCSX2 needs and no system or vcpkg version fits, built here so that nothing extra has to be shipped.
PCSX2_LIBRARIES = {
    "sdl": ("https://github.com/libsdl-org/SDL/releases/download/release-3.4.12/SDL3-3.4.12.tar.gz", "f07b958a9ac5020fb7a44cadb957f658b2149c3c8abb4f63145fac9303249db7"),
    "plutovg": ("https://github.com/sammycage/plutovg/archive/v1.3.2.tar.gz", "7bd4e79ce18b1d47517e7e91fbb7cf19d4f01942804a519bc7c0bf32b6325dd5"),
    "plutosvg": ("https://github.com/sammycage/plutosvg/archive/v0.0.7.tar.gz", "78561b571ac224030cdc450ca2986b4de915c2ba7616004a6d71a379bffd15f3"),
    "rapidyaml": ("https://github.com/biojppm/rapidyaml/releases/download/v0.12.1/rapidyaml-0.12.1-src.tgz", "e9efcdd17f86287748793cf21d106e461fcad8d103a3e5a23632afe93828660d"),
    "shaderc": ("https://github.com/google/shaderc/archive/v2026.2.tar.gz", "f924178e75e3293082481b25ed64d5e48a795b479dac3bd3c83d23070855df42"),
    "shaderc/third_party/glslang": ("https://github.com/KhronosGroup/glslang/archive/275822a6261ee689aadb1da5f09a0ec2f058685c.tar.gz", "971848a1cc639ce8dc244e778b17efe0f690e32ac398a75e31d1c67ad06d3e0a"),
    "shaderc/third_party/spirv-headers": ("https://github.com/KhronosGroup/SPIRV-Headers/archive/58006c901d1d5c37dece6b6610e9af87fa951375.tar.gz", "a6cb1b300bb8171795e116457e858e555334749f9cacaed8068ae0ef8681110c"),
    "shaderc/third_party/spirv-tools": ("https://github.com/KhronosGroup/SPIRV-Tools/archive/6337eb62cadd7d124ac6789bf39c0f71148f0a73.tar.gz", "e156be0bd81c8812f1bff8e520422bfa9df61b3045587b9eb483185f1074a7b2"),
}


def build_pcsx2_libraries(extra):
    sources, installed = ROOT / "build/pcsx2-libraries-src", ROOT / f"build/pcsx2-libraries-{RID}"
    stamp, wanted = installed / "stamp.txt", json.dumps([PCSX2_LIBRARIES, extra])
    if stamp.exists() and stamp.read_text() == wanted:
        return installed
    for name, file in PCSX2_LIBRARIES.items():
        folder = sources / name
        shutil.rmtree(folder, ignore_errors=True)
        folder.mkdir(parents=True)
        with tarfile.open(fileobj=io.BytesIO(download(*file))) as archive:
            for member in archive.getmembers():
                member.name = member.name.partition("/")[2]
                if member.name:
                    archive.extract(member, folder, filter="data")
    options = {
        "sdl": [f"-DSDL_{part}=OFF" for part in "SHARED VIDEO RENDER GPU POWER SENSOR DIALOG TRAY TEST_LIBRARY".split()] + ["-DSDL_STATIC=ON", "-DSDL_UNIX_CONSOLE_BUILD=ON"],
        "plutovg": ["-DPLUTOVG_BUILD_EXAMPLES=OFF"],
        "plutosvg": ["-DPLUTOSVG_ENABLE_FREETYPE=ON", "-DPLUTOSVG_BUILD_EXAMPLES=OFF"],
        "rapidyaml": [],
        "shaderc": ["-DSHADERC_SKIP_TESTS=ON", "-DSHADERC_SKIP_EXAMPLES=ON", "-DSHADERC_SKIP_COPYRIGHT_CHECK=ON", "-DSPIRV_SKIP_EXECUTABLES=ON",
                    "-DENABLE_GLSLANG_BINARIES=OFF", "-DSHADERC_ENABLE_SHARED_CRT=ON"],
    }
    for name, own in options.items():
        out = ROOT / f"build/pcsx2-{name}-{RID}"
        run("cmake", "-S", sources / name, "-B", out, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release", "-DCMAKE_POSITION_INDEPENDENT_CODE=ON", "-DBUILD_SHARED_LIBS=OFF",
            f"-DCMAKE_INSTALL_PREFIX={installed.as_posix()}", f"-DCMAKE_PREFIX_PATH={installed.as_posix()}", *own, *extra)
        if name == "shaderc":
            run("cmake", "--build", out, "--target", "shaderc_combined", "--parallel", JOBS)
            shutil.copy2(next(p for p in out.rglob("*shaderc_combined.*") if p.suffix in (".a", ".lib")), installed / "lib")
            shutil.copytree(sources / "shaderc/libshaderc/include/shaderc", installed / "include/shaderc", dirs_exist_ok=True)
        else:
            run("cmake", "--build", out, "--target", "install", "--parallel", JOBS)
    stamp.write_text(wanted)
    return installed


def build_pcsx2(extra):
    """PCSX2's own build, with native/pcsx2 in place of its window. Needs Clang or Visual Studio 2022.

    Linux needs the packages libpng-dev libjpeg-dev libzstd-dev liblz4-dev libwebp-dev libfreetype-dev libcurl4-openssl-dev libpcap-dev
    libfontconfig-dev libudev-dev libdbus-1-dev libaio-dev; on Windows vcpkg has the same libraries.
    """
    libraries = build_pcsx2_libraries(extra)
    source, out = stage("pcsx2"), ROOT / f"build/pcsx2-{RID}"
    off = "ENABLE_QT_UI ENABLE_TESTS WAYLAND_API USE_BACKTRACE USE_OPENGL".split()
    # DISABLE_ADVANCE_SIMD builds the graphics code for several kinds of processor and picks the right one when it starts.
    run("cmake", "-S", source, "-B", out, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release", "-DDISABLE_ADVANCE_SIMD=ON", *[f"-D{name}=OFF" for name in off],
        f"-DCMAKE_PREFIX_PATH={libraries.as_posix()}", f"-DRICHEMU_NATIVE_DIR={(ROOT / 'native').as_posix()}", *extra)
    run("cmake", "--build", out, "--target", "richemu_pcsx2", "--parallel", JOBS, "--", "-k", "0")  # all mistakes at once
    dist = publish(out, "richemu_pcsx2")
    resources = dist / "resources/pcsx2"
    shutil.rmtree(resources, ignore_errors=True)
    shutil.copytree(source / "bin/resources", resources, ignore=shutil.ignore_patterns("icons", "sounds", "fullscreenui", "cover-placeholder.png", "game_controller_db.txt"))


def build_rpcs3(extra):
    """RPCS3's own build, with native/rpcs3 in place of its windows, so without Qt. Needs Clang 19 or Visual Studio 2022, and on Linux LLVM 20 or newer.

    Linux needs the packages llvm-20-dev libpolly-20-dev libvulkan-dev libopenal-dev libglew-dev libudev-dev libcurl4-openssl-dev libpng-dev libx11-dev.
    """
    source, out = stage("rpcs3"), ROOT / f"build/rpcs3-{RID}"
    windows = os.name == "nt"
    # RPCS3's own builds of FFmpeg and LLVM, which it is developed with. Its scripts can't tell which ones in a copy without Git.
    (out / "3rdparty/ffmpeg").mkdir(parents=True, exist_ok=True)
    if not (out / "3rdparty/ffmpeg.zip").exists():
        kind, checksum = ("windows", "1e405713b6a3de7b0c550948d3d9871f13dc9e99aaab0dd980d6054b9a351ba3") if windows else ("linux", "cb623d6492d405ce2ff1778c960f1f52393efa1df774cb27af8686d33a831354")
        (out / "3rdparty/ffmpeg.zip").write_bytes(download(f"https://github.com/RPCS3/ffmpeg-core/releases/download/649d9d9/ffmpeg-{kind}-x64.zip", checksum))
    if windows and not (out / "llvm").exists():
        (out / "llvm.7z").write_bytes(download("https://github.com/RPCS3/llvm-mirror/releases/download/custom-build-win-23.1.6/llvmlibs_mt.7z",
                                               "2ce8f76602f79a408178d8806a0de03c4aa6437e94bca34f4dd7d1f82024d704"))
        (out / "llvm").mkdir()
        run(Path(os.environ["SystemRoot"]) / "System32/tar.exe", "-xf", out / "llvm.7z", "-C", out / "llvm")
    off = ("USE_NATIVE_INSTRUCTIONS USE_FAUDIO USE_LIBEVDEV USE_DISCORD_RPC USE_OPENXR USE_GAMEMODE USE_SDL USE_LTO BUILD_LLVM "
           "USE_SYSTEM_CURL USE_SYSTEM_FFMPEG").split()
    run("cmake", "-S", source, "-B", out, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release", *[f"-D{name}=OFF" for name in off],
        "-DWITH_LLVM=ON", "-DSTATIC_LINK_LLVM=ON", *[f"-D{name}={'OFF' if windows else 'ON'}" for name in ("USE_SYSTEM_ZLIB", "USE_SYSTEM_LIBPNG")],
        # Its LLVM and FFmpeg have Microsoft's C library linked in, and everything in one file must agree on that.
        *([f"-DLLVM_DIR={(out / 'llvm/llvm_build/lib/cmake/llvm').as_posix()}", "-DCMAKE_POLICY_DEFAULT_CMP0091=NEW",
           "-DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded", "-Dprotobuf_MSVC_STATIC_RUNTIME=ON"] if windows else []),
        f"-DRICHEMU_NATIVE_DIR={(ROOT / 'native').as_posix()}", *extra)
    # RichEMU's own files first, which shows a mistake in them in minutes instead of after everything else.
    run("cmake", "--build", out, "--parallel", JOBS, "--target", *[f"{(ROOT / 'native/rpcs3' / name).as_posix()}^" for name in ("richemu_rpcs3.cpp", "pad.cpp", "texts.cpp")])
    run("cmake", "--build", out, "--target", "richemu_rpcs3", "--parallel", JOBS, "--", "-k", "0")  # all mistakes at once
    dist = publish(out, "richemu_rpcs3")
    resources = dist / "resources/rpcs3"
    shutil.rmtree(resources, ignore_errors=True)
    shutil.copytree(source / "bin/Icons", resources / "Icons")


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
    out = build_folder("achievements")
    run("cmake", "-S", ROOT / "native/achievements", "-B", out, "-DCMAKE_BUILD_TYPE=Release", *extra)
    run("cmake", "--build", out, "--config", "Release", "--parallel", JOBS)
    publish(out, "richemu_achievements")


if __name__ == "__main__":
    {"ares": build_ares, "ppsspp": build_ppsspp, "dolphin": build_dolphin, "xemu": build_xemu, "vita3k": build_vita3k, "pcsx2": build_pcsx2, "rpcs3": build_rpcs3, "achievements": build_achievements,
     "mgba": build_plain("mgba", "mgba"), "melonds": build_plain("melonds", "melonDS"),
     "pcsx": build_plain("pcsx", "pcsx_rearmed"), "ymir": build_plain("ymir", "ymir"),
     "flycast": build_plain("flycast", "flycast", patched=True)}[sys.argv[1]]([*(android_options() if ANDROID else []), *sys.argv[2:]])
