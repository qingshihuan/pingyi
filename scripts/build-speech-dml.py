"""Build the isolated Windows DirectML recognizer/voice adapter from pinned sources."""
import argparse
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import tarfile
import tempfile
import urllib.request
import zipfile

SHERPA = "sherpa-onnx-2.0.4"
ORT = "microsoft.ml.onnxruntime.directml"
DML = "microsoft.ai.directml"
NUGET = "https://api.nuget.org/v3-flatcontainer"
SOURCES = {
    SHERPA + ".tar.gz": ("https://codeload.github.com/k2-fsa/sherpa-onnx/tar.gz/refs/tags/v2.0.4",
                         "f3688e5c97c6f2bf8cfd2bcfb4740005373a281054663162c52b026eebca2de1"),
    ORT + ".nupkg": (f"{NUGET}/{ORT}/1.24.4/{ORT}.1.24.4.nupkg",
                     "57e9f11b73437bef7a309496135d4c1f96b1a8e9ddba60013fa27bfc1d788681"),
    DML + ".nupkg": (f"{NUGET}/{DML}/1.15.4/{DML}.1.15.4.nupkg",
                     "4e7cb7ddce8cf837a7a75dc029209b520ca0101470fcdf275c1f49736a3615b9"),
}


def patch(path, changes, expected=1):
    before = text = path.read_text(encoding="utf-8")
    for old, new in changes:
        if text.count(old) != expected:
            raise ValueError(f"Unexpected {path.name}: {old}")
        text = text.replace(old, new)
    if text != before:
        path.write_text(text, encoding="utf-8")


def build(temp, dst, cache):
    for name, (url, sha) in SOURCES.items():
        path = (cache or temp) / name
        if not path.exists():
            with urllib.request.urlopen(url, timeout=120) as response, path.open("wb") as out:
                shutil.copyfileobj(response, out)
        if hashlib.sha256(path.read_bytes()).hexdigest() != sha:
            raise ValueError(f"Source checksum mismatch: {name}")
        if name.endswith(".gz"):
            with tarfile.open(path) as archive:
                archive.extractall(temp, filter="data")
        else:
            with zipfile.ZipFile(path) as archive:
                archive.extractall(temp / path.stem)

    src = temp / SHERPA
    shutil.copy2(Path(__file__).resolve().parents[1] / "packaging/speech/directml.cpp", src)
    with (src / "sherpa-onnx/c-api/CMakeLists.txt").open("a", encoding="utf-8") as out:
        out.write("\ntarget_sources(sherpa-onnx-c-api PRIVATE ${PROJECT_SOURCE_DIR}/directml.cpp)\n"
                  "target_link_libraries(sherpa-onnx-c-api dxgi d3d12 gdi32)\n")
    ort = temp / ORT / "runtimes/win-x64/native"
    dml = temp / DML / "bin/x64-win"
    if cache:
        # Each dependency is verified by its upstream URL_HASH at configure time.
        for pattern in ("*.tar.gz", "*.zip"):
            for p in (cache / SHERPA).glob(pattern):
                shutil.copy2(p, src / p.name)
    patch(src / "CMakeLists.txt", [
        ("include(onnxruntime)", f"""
add_library(onnxruntime SHARED IMPORTED)
set_target_properties(onnxruntime PROPERTIES
  IMPORTED_IMPLIB "{ort.as_posix()}/onnxruntime.lib"
  IMPORTED_LOCATION "{ort.as_posix()}/onnxruntime.dll")
include_directories("{temp.as_posix()}/{ORT}/build/native/include" "{temp.as_posix()}/{DML}/include")
"""),
        ("set(CMAKE_INTERPROCEDURAL_OPTIMIZATION ON)", "set(CMAKE_INTERPROCEDURAL_OPTIMIZATION OFF)"),
    ])
    # One device per worker. Fail closed on provider initialization errors.
    patch(src / "sherpa-onnx/csrc/session.cc", [
        # Keep small, frequently called transducer graphs on CPU. More aggressive
        # ORT fusion can crash while compiling the dynamic Zipformer encoder.
        ('if (ToLowerAscii(provider_name) == "openvino" &&',
         'if ((ToLowerAscii(provider_name) == "openvino" || ToLowerAscii(provider_name) == "directml") &&'),
        ("sess_opts.DisableMemPattern();\n      sess_opts.SetExecutionMode(ORT_SEQUENTIAL);",
         "sess_opts.DisableMemPattern();\n      sess_opts.SetExecutionMode(ORT_SEQUENTIAL);\n"
         "      sess_opts.SetGraphOptimizationLevel(GraphOptimizationLevel::ORT_ENABLE_BASIC);"),
        ('#include <algorithm>', '''#include <algorithm>
#include <stdexcept>
static int32_t py_dml_index = -1;
static int py_sessions = 0;
extern "C" __declspec(dllexport) void py_dml_select(int index) { py_dml_index = index; }
extern "C" __declspec(dllexport) int py_dml_sessions() { return py_sessions; }'''),
        ("int32_t device_id = 0;\n      OrtStatus *status =",
         "const int32_t device_id = py_dml_index;\n      OrtStatus *status ="),
        ('''        const char *msg = api.GetErrorMessage(status);
        SHERPA_ONNX_LOGE("Failed to enable DirectML: %s. Fallback to cpu", msg);
        api.ReleaseStatus(status);
      }''', '''        api.ReleaseStatus(status);
        throw std::runtime_error("DirectML provider unavailable");
      }
      ++py_sessions;'''),
    ])
    # The incremental INT8 token decoder is much slower across the GPU boundary.
    patch(src / "sherpa-onnx/csrc/offline-qwen3-asr-model.cc", [
        ("sess_opts_decoder_(GetSessionOptions(config)),",
         'sess_opts_decoder_(GetSessionOptions(config.num_threads, "cpu")),'),
    ], expected=2)
    cmake = os.environ.get("PINGYI_CMAKE", "cmake")
    flags = ["-G", "Ninja"] if shutil.which("cl") and shutil.which("ninja") else ["-A", "x64"]
    out = temp / "build"
    subprocess.run([cmake, "-S", src, "-B", out, *flags, "-DCMAKE_BUILD_TYPE=Release",
                    "-DCMAKE_POLICY_VERSION_MINIMUM=3.5", "-DBUILD_SHARED_LIBS=ON",
                    "-DSHERPA_ONNX_ENABLE_DIRECTML=ON", "-DSHERPA_ONNX_ENABLE_BINARY=OFF",
                    "-DSHERPA_ONNX_ENABLE_PORTAUDIO=OFF", "-DSHERPA_ONNX_ENABLE_WEBSOCKET=OFF",
                    "-DSHERPA_ONNX_ENABLE_SPEAKER_DIARIZATION=OFF", "-DSHERPA_ONNX_ENABLE_TESTS=OFF"],
                   check=True, cwd=temp)
    subprocess.run([cmake, "--build", out, "--target", "sherpa-onnx-c-api",
                    "--config", "Release", "--parallel", "6"], check=True, cwd=temp)
    dst.mkdir(exist_ok=True, parents=True)
    for p in (next(out.rglob("sherpa-onnx-c-api.dll")), ort / "onnxruntime.dll",
              ort / "onnxruntime_providers_shared.dll", dml / "DirectML.dll"):
        shutil.copy2(p, dst / p.name)
    for package, license_file, label in [(ORT, "LICENSE", "ort"), (DML, "LICENSE.txt", "directml")]:
        shutil.copy2(temp / package / license_file, dst / f"LICENSE-{label}.txt")
        shutil.copy2(temp / package / "ThirdPartyNotices.txt", dst / f"NOTICES-{label}.txt")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("output", type=Path)
    parser.add_argument("--cache", type=Path, default=os.environ.get("PINGYI_SPEECH_CACHE"))
    args = parser.parse_args()
    if args.cache:
        args.cache.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="py-dml-") as work:
        build(Path(work).resolve(), args.output.resolve() / "speech-dml", args.cache)
