"""Build only the pinned CPU speech and device adapters, never model weights."""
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


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("output", type=Path)
    parser.add_argument("--cache", type=Path)
    args = parser.parse_args()
    dst = args.output.resolve()
    dst.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="pingyi-speech-") as td:
        temp = Path(td)
        for name, (url, digest) in SOURCES.items():
            path = args.cache / name if args.cache else temp / name
            if not path.is_file():
                for attempt in range(3):
                    try:
                        with urllib.request.urlopen(url, timeout=120) as response, path.open("wb") as out:
                            shutil.copyfileobj(response, out)
                        break
                    except OSError:
                        if attempt == 2:
                            raise
                        time.sleep(2)
            if hashlib.sha256(path.read_bytes()).hexdigest() != digest:
                raise RuntimeError(f"Source checksum mismatch: {name}")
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
        # CPU-only static backends. Never scan user-controlled folders for plugins.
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
        cmake = os.environ.get("PINGYI_CMAKE", "cmake")
        subprocess.run([cmake, "-S", src, "-B", build, *flags, "-DCMAKE_BUILD_TYPE=Release",
                        "-DBUILD_SHARED_LIBS=OFF", "-DCMAKE_POSITION_INDEPENDENT_CODE=ON",
                        "-DGGML_NATIVE=OFF", "-DGGML_OPENMP=OFF", "-DGGML_BLAS=OFF",
                        "-DGGML_BACKEND_DL=OFF", "-DGGML_AVX2=ON", "-DGGML_AVX512=OFF",
                        "-DGGML_BMI2=OFF", "-DGGML_CUDA=OFF", "-DGGML_VULKAN=OFF",
                        "-DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded"], cwd=temp, check=True)
        subprocess.run([cmake, "--build", build, "--target", "pingyi-voice", "pingyi-audio",
                        "--config", "Release", "--parallel", "4"], cwd=temp, check=True)
        for name in ("pingyi-audio", "pingyi-voice"):
            filename = name + ".dll" if win else "lib" + name + ".so"
            library = next(build.rglob(filename))
            shutil.copy2(library, dst / filename)
        for name in ("qwentts", "ggml"):
            source = src if name == "qwentts" else src / "ggml"
            shutil.copy2(source / "LICENSE", dst / f"LICENSE-{name}.txt")


if __name__ == "__main__":
    main()
