"""Build pinned speech and device adapters, never model weights."""
import argparse
import hashlib
from pathlib import Path
import os
import shutil
import subprocess
import sys
import tarfile
import tempfile
import time
import urllib.request
import struct

ROOT = Path(__file__).resolve().parent.parent
QWEN = "f7e9ad57e01b2fb6a3f55785d683e09a19cc0153"
GGML = "9b044a1dabb929ba14444fab3fdff5ddebe067ee"
SOURCES = {
    "qwen.tar.gz": (f"https://codeload.github.com/ServeurpersoCom/qwentts.cpp/tar.gz/{QWEN}",
                    "cafacf085110450f7d1699a79048d9b94da8281e9591645e43237f67e99de649"),
    "ggml.tar.gz": (f"https://codeload.github.com/ServeurpersoCom/ggml/tar.gz/{GGML}",
                    "e3f86f7a395835691648aa660bf9c3cb4b79f14d4a9cb978c3911d521be5fb60"),
    "miniaudio.h": ("https://raw.githubusercontent.com/mackron/miniaudio/0.11.26/miniaudio.h",
                    "6b376c7fbb1352ba1e0e432ab66069b335ea9405e45cb6c30b97ef0f3c9c3e0e"),
}
ADAPTERS = """
add_library(pingyi-audio SHARED audio.c)
add_library(pingyi-voice SHARED voice.cpp)
target_link_libraries(pingyi-voice PRIVATE qwen-core)
if(NOT WIN32)
    target_link_libraries(pingyi-audio PRIVATE dl pthread m)
    target_link_options(pingyi-voice PRIVATE -static-libstdc++ -static-libgcc)
endif()
"""

SDK_VERSION = "1.4.328.1"
SDKS = {
    "windows": (f"vulkansdk-windows-X64-{SDK_VERSION}.exe",
                "a8675df6d538079c2a719a9373994948091db785b48f142e024254e76348d16c"),
    "linux": (f"vulkansdk-linux-x86_64-{SDK_VERSION}.tar.xz",
              "241e75b56c91c0d210ed07a7c638ec05a3e5b0e4c66ba9f0ba0f102d823ad6bf"),
}


def fetch(path, url, digest):
    if not path.is_file():
        request = urllib.request.Request(url, headers={
            "User-Agent": "PingYi release builder (https://github.com/qingshihuan/pingyi)"
        })
        for attempt in range(3):
            try:
                with urllib.request.urlopen(request, timeout=180) as response, path.open("wb") as out:
                    shutil.copyfileobj(response, out)
                break
            except OSError:
                if attempt == 2:
                    raise
                time.sleep(2)
    with path.open("rb") as src:
        hasher = hashlib.sha256()
        for chunk in iter(lambda: src.read(1048576), b""):
            hasher.update(chunk)
    if hasher.hexdigest() != digest:
        raise RuntimeError(f"Source checksum mismatch: {path.name}")


def prepare_vulkan(temp, cache):
    # Keep the build SDK out of the distributable and the machine's installed SDKs.
    if os.environ.get("VULKAN_SDK"):
        return
    platform = "windows" if sys.platform == "win32" else "linux"
    name, digest = SDKS[platform]
    archive = (cache or temp) / name
    fetch(archive, f"https://sdk.lunarg.com/sdk/download/{SDK_VERSION}/{platform}/{name}", digest)
    if platform == "windows":
        sdk = temp / "sdk"
        sdk.mkdir()
        # The pinned Qt installer stores Bin, Include, Lib as independent 7z
        # archives. Extract just the build tools without running the installer.
        with archive.open("rb") as source:
            for offset in (30520909, 191629799, 193480385):
                source.seek(offset)
                header = source.read(32)
                if not header.startswith(b"7z\xbc\xaf\x27\x1c"):
                    raise RuntimeError("Unexpected Vulkan SDK archive format")
                part = temp / "component.7z"
                part.write_bytes(header + source.read(sum(struct.unpack_from("<QQ", header, 12))))
                subprocess.run(["tar.exe", "-xf", part, "-C", sdk], check=True)
    else:
        sdk = temp / SDK_VERSION / "x86_64"
        subprocess.run(["tar", "-xJf", archive, "-C", temp, f"{SDK_VERSION}/x86_64"], check=True)
    os.environ["VULKAN_SDK"] = str(sdk)
    os.environ["PATH"] = str(sdk / "bin") + os.pathsep + os.environ["PATH"]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("output", type=Path)
    parser.add_argument("--voice-output", type=Path,
                        help="Separate Qwen3-TTS staging directory (development builds default to output)")
    parser.add_argument("--cache", type=Path, default=os.environ.get("PINGYI_SPEECH_CACHE"))
    parser.add_argument("--vulkan", action="store_true", help="Build a separate Vulkan voice library")
    args = parser.parse_args()
    if args.cache:
        args.cache.mkdir(parents=True, exist_ok=True)
    dst = args.output.resolve()
    dst.mkdir(parents=True, exist_ok=True)
    voice_dst = args.voice_output.resolve() if args.voice_output else dst
    voice_dst.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="pingyi-speech-") as td:
        temp = Path(td)
        if args.vulkan:
            prepare_vulkan(temp, args.cache)
        for name, (url, digest) in SOURCES.items():
            path = args.cache / name if args.cache else temp / name
            fetch(path, url, digest)
            if name.endswith(".gz"):
                with tarfile.open(path) as archive:
                    archive.extractall(temp, filter="data")
            elif path.parent != temp:
                shutil.copy2(path, temp / name)

        src = temp / ("qwentts.cpp-" + QWEN)
        shutil.copytree(temp / ("ggml-" + GGML), src / "ggml", dirs_exist_ok=True)
        for name in ("audio.c", "voice.cpp"):
            shutil.copy2(ROOT / "packaging" / "speech" / name, src / name)
        shutil.copy2(temp / "miniaudio.h", src / "miniaudio.h")
        # Statically linked backends. Never scan user-controlled folders for plugins.
        header = src / "src" / "backend.h"
        text = header.read_text(encoding="utf-8")
        if text.count("ggml_backend_load_all();") != 1:
            raise RuntimeError("Unexpected upstream backend setup")
        header.write_text(text.replace("ggml_backend_load_all();", ""), encoding="utf-8")
        with (src / "CMakeLists.txt").open("a", encoding="utf-8") as out:
            out.write(ADAPTERS)
        build = temp / "build"
        win = sys.platform == "win32"
        flags = ["-G", "Ninja"] if shutil.which("ninja") and (not win or shutil.which("cl")) else []
        if win and not flags:
            flags = ["-A", "x64"]
        # A path or PE timestamp change alone would invalidate the user's voice cache.
        # Both supported release toolchains can remap __FILE__ before compilation.
        if win:
            remap = f'/experimental:deterministic "/pathmap:{temp}=." /Brepro'
            flags.append("-DCMAKE_SHARED_LINKER_FLAGS_INIT=/Brepro")
        else:
            remap = f'"-ffile-prefix-map={temp}=."'
        flags.extend(f"-DCMAKE_{lang}_FLAGS_INIT={remap}" for lang in ("C", "CXX"))
        cmake = os.environ.get("PINGYI_CMAKE", "cmake")
        subprocess.run([cmake, "-S", src, "-B", build, *flags, "-DCMAKE_BUILD_TYPE=Release",
                        "-DBUILD_SHARED_LIBS=OFF", "-DCMAKE_POSITION_INDEPENDENT_CODE=ON", "-DCMAKE_SKIP_RPATH=ON",
                        "-DGGML_NATIVE=OFF", "-DGGML_OPENMP=OFF", "-DGGML_BLAS=OFF",
                        "-DGGML_BACKEND_DL=OFF", "-DGGML_AVX2=ON", "-DGGML_AVX512=OFF",
                        "-DGGML_BMI2=OFF", "-DGGML_CUDA=OFF", "-DGGML_VULKAN=" + ("ON" if args.vulkan else "OFF"),
                        "-DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded"], cwd=temp, check=True)
        targets = ["pingyi-voice"] if args.vulkan else ["pingyi-voice", "pingyi-audio"]
        subprocess.run([cmake, "--build", build, "--target", *targets,
                        "--config", "Release", "--parallel", "4"], cwd=temp, check=True)
        for name in targets:
            filename = name + ".dll" if win else "lib" + name + ".so"
            library = next(build.rglob(filename))
            suffix = "-vulkan" if args.vulkan else ""
            destination = voice_dst if name == "pingyi-voice" else dst
            shutil.copy2(library, destination / (library.stem + suffix + library.suffix))
        for name in ("qwentts", "ggml"):
            source = src if name == "qwentts" else src / "ggml"
            shutil.copy2(source / "LICENSE", voice_dst / f"LICENSE-{name}.txt")


if __name__ == "__main__":
    main()
