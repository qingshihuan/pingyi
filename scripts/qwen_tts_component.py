#!/usr/bin/env python3
"""Package the optional Qwen3-TTS libraries and pin them in the desktop release."""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path
import re
import stat
import tarfile
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[1]
MANIFEST = "qwen-tts-runtime.json"
LIBRARIES = {
    "win-x64": ("pingyi-voice.dll", "pingyi-voice-vulkan.dll"),
    "linux-x64": ("libpingyi-voice.so", "libpingyi-voice-vulkan.so"),
}
LICENSES = ("LICENSE-qwentts.txt", "LICENSE-ggml.txt", "LICENSE-PingYi.txt")
LIMIT = 256 * 1024 * 1024


def asset_name(runtime: str, version: str) -> str:
    if runtime not in LIBRARIES or len(version) > 64 or not re.fullmatch(
        r"[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z]+(?:[.\-][0-9A-Za-z]+)*)?", version
    ):
        raise ValueError("Invalid Qwen3-TTS runtime or release version")
    return f"PingYi-QwenTTS-{version}-{runtime}.zip"


def metadata(name: str, data: bytes) -> dict:
    if not 0 < len(data) <= LIMIT or (name in LICENSES and len(data) < 100):
        raise ValueError(f"Unexpected component file size: {name}")
    return {"name": name, "size": len(data), "sha256": hashlib.sha256(data).hexdigest()}


def describe(archive: Path, runtime: str, version: str) -> dict:
    if archive.is_symlink() or not 0 < archive.stat().st_size <= LIMIT:
        raise ValueError("Invalid Qwen3-TTS archive")
    files = []
    with zipfile.ZipFile(archive) as bundle:
        if bundle.namelist() != [*LIBRARIES[runtime], *LICENSES]:
            raise ValueError("Unexpected Qwen3-TTS file list")
        if sum(entry.file_size for entry in bundle.infolist()) > 2 * LIMIT:
            raise ValueError("Qwen3-TTS archive exceeds extraction limit")
        for entry in bundle.infolist():
            if entry.file_size > LIMIT or not stat.S_ISREG(entry.external_attr >> 16):
                raise ValueError(f"Invalid component file: {entry.filename}")
            files.append(metadata(entry.filename, bundle.read(entry)))
    package = metadata(asset_name(runtime, version), archive.read_bytes())
    return {"schemaVersion": 1, "version": version, "runtime": runtime,
            "asset": package["name"], "size": package["size"], "sha256": package["sha256"],
            "files": files}


def package(source: Path, publish: Path, assets: Path, runtime: str, version: str) -> Path:
    name = asset_name(runtime, version)
    if not publish.is_dir() or assets.resolve().is_relative_to(publish.resolve()):
        raise ValueError("Desktop output must exist and must not contain the component archive")
    assets.mkdir(parents=True, exist_ok=True)
    archive = assets / name
    with tempfile.TemporaryDirectory(dir=assets) as work:
        temp = Path(work) / name
        with zipfile.ZipFile(temp, "w") as bundle:
            for filename in (*LIBRARIES[runtime], *LICENSES):
                path = ROOT / "LICENSE" if filename == "LICENSE-PingYi.txt" else source / filename
                if not path.is_file() or path.is_symlink() or not 0 < path.stat().st_size <= LIMIT:
                    raise ValueError(f"Missing or invalid Qwen3-TTS input: {filename}")
                # Exclude build paths and timestamps so identical libraries can use the same cache.
                entry = zipfile.ZipInfo(filename)
                entry.create_system = 3
                entry.external_attr = (stat.S_IFREG | 0o644) << 16
                bundle.writestr(entry, path.read_bytes(), compress_type=zipfile.ZIP_DEFLATED)
        manifest = describe(temp, runtime, version)
        temp.replace(archive)
    (publish / MANIFEST).write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8", newline="\n")
    return archive


def verify_release(assets: Path, runtime: str, version: str) -> None:
    """Check the finished portable update against its separate release asset."""
    archive = assets / asset_name(runtime, version)
    expected = describe(archive, runtime, version)
    base = f"PingYi-Complete-{version}-{runtime}"
    if runtime == "win-x64":
        with zipfile.ZipFile(assets / (base + ".zip")) as app:
            names = app.namelist()
            raw = app.read(MANIFEST)
    else:
        with tarfile.open(assets / (base + ".tar.gz"), "r:gz") as app:
            names = app.getnames()
            with app.extractfile("./" + MANIFEST) as stream:
                raw = stream.read()
    if json.loads(raw) != expected:
        raise ValueError("Desktop manifest does not match the Qwen3-TTS release asset")
    if sum(name.removeprefix("./") == MANIFEST for name in names) != 1:
        raise ValueError("Desktop manifest is missing or duplicated")
    if any("pingyi-voice" in name.lower() or "pingyi-qwentts-" in name.lower() for name in names):
        raise ValueError("Optional Qwen3-TTS binaries must not be bundled with the desktop app")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", choices=LIBRARIES, required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--assets", type=Path, required=True)
    parser.add_argument("--source", type=Path, help="Native speech build directory")
    parser.add_argument("--publish", type=Path, help="Desktop publish directory")
    parser.add_argument("--verify-release", action="store_true", help="Validate the final release pair")
    args = parser.parse_args()
    if args.verify_release:
        verify_release(args.assets, args.runtime, args.version)
        print(f"Qwen3-TTS release pair verified for {args.runtime}")
    elif args.source and args.publish:
        archive = package(args.source, args.publish, args.assets, args.runtime, args.version)
        print(f"Qwen3-TTS runtime: {archive} ({archive.stat().st_size} bytes)")
    else:
        parser.error("Supply --source and --publish or --verify-release")


if __name__ == "__main__":
    main()
