#!/usr/bin/env bash
set -euo pipefail

version="${1:-0.1.0}"
if [[ ${#version} -gt 64 || ! "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z]+([.-][0-9A-Za-z]+)*)?$ ]]; then
  echo "Expected major.minor.patch with an optional prerelease suffix" >&2
  exit 2
fi
edition="${2:-complete}"
if [[ "$edition" != "complete" ]]; then
  echo "Only the complete edition is published" >&2
  exit 2
fi
project_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
edition_suffix="-complete"
archive_prefix="PingYi-Complete"
package_name="pingyi-complete"
install_name="pingyi-complete"
desktop_name="pingyi-complete.desktop"
runtime_source="${PINGYI_LLAMA_RUNTIME_SOURCE:-}"
if [[ -z "$runtime_source" || ! -d "$runtime_source" ]]; then
  echo "Publishing requires PINGYI_LLAMA_RUNTIME_SOURCE" >&2
  exit 1
fi
publish_dir="$project_root/artifacts/publish/linux-x64$edition_suffix"
deb_root="$project_root/artifacts/deb-root$edition_suffix"

rm -rf -- "$publish_dir"
dotnet publish "$project_root/src/PingYi.App/PingYi.App.csproj" \
  -c Release -r linux-x64 --self-contained true -o "$publish_dir" \
  -p:Version="$version" \
  -p:PublishSingleFile=false \
  -p:PublishTrimmed=true \
  -p:TrimMode=partial \
  -p:PublishReadyToRun=false \
  -p:DebugType=None \
  -p:DebugSymbols=false

find "$publish_dir" -type f -name '*.pdb' -delete
voice_dir="$project_root/artifacts/speech-runtime-build/linux-x64-$version"
mkdir -p "$voice_dir"
if [[ "${PINGYI_SPEECH_UBUNTU22_BUILD:-}" == "1" ]]; then
  # Link against the oldest supported glibc. Use the host's .NET SDK for the app.
  docker run --rm -v "$project_root:/work:ro" -v "$publish_dir:/out" -v "$voice_dir:/voice" -w /work ubuntu:22.04 bash -eu -c '
    export DEBIAN_FRONTEND=noninteractive
    apt-get update
    apt-get install -y --no-install-recommends python3 ca-certificates g++ cmake ninja-build git xz-utils
    export PINGYI_SPEECH_CACHE=/tmp/speech-cache
    python3 scripts/build-speech.py /out --voice-output /voice
    python3 scripts/build-speech.py /out --voice-output /voice --vulkan'
else
  python3 "$project_root/scripts/build-speech.py" "$publish_dir" --voice-output "$voice_dir"
  python3 "$project_root/scripts/build-speech.py" "$publish_dir" --voice-output "$voice_dir" --vulkan
fi
python3 "$project_root/scripts/qwen_tts_component.py" --source "$voice_dir" --publish "$publish_dir" \
  --assets "$project_root/artifacts" --runtime linux-x64 --version "$version"
if [[ "$edition" == "complete" ]]; then
  runtime_source="${PINGYI_LLAMA_RUNTIME_SOURCE:-}"
  if [[ -z "$runtime_source" || ! -d "$runtime_source" ]]; then
    echo "Complete edition requires PINGYI_LLAMA_RUNTIME_SOURCE" >&2
    exit 1
  fi
  mkdir -p "$publish_dir/llama-runtime"
  cp -a "$runtime_source/." "$publish_dir/llama-runtime/"
  printf 'PingYi Complete\n' > "$publish_dir/pingyi-complete.edition"
fi
cp "$project_root/LICENSE" "$project_root/THIRD_PARTY_NOTICES.md" "$publish_dir/"
# The in-app updater uses the tarball. Set modes on the shared tree before creating either package.
chmod 0755 "$publish_dir/PingYi.App" "$publish_dir/llama-runtime/vulkan/llama-server" \
  "$publish_dir/llama-runtime/cpu/llama-server"
python3 "$project_root/scripts/collect-release-licenses.py" "$publish_dir"
python3 "$project_root/scripts/audit-release-dependencies.py" --require-licenses "$publish_dir"

python3 "$project_root/scripts/audit-secrets.py" --directory "$publish_dir"

tar -C "$publish_dir" -czf "$project_root/artifacts/$archive_prefix-$version-linux-x64.tar.gz" .
python3 "$project_root/scripts/qwen_tts_component.py" --verify-release \
  --assets "$project_root/artifacts" --runtime linux-x64 --version "$version"

rm -rf -- "$deb_root"
mkdir -p "$deb_root/DEBIAN" "$deb_root/opt/$install_name" \
  "$deb_root/usr/bin" "$deb_root/usr/share/applications" "$deb_root/usr/share/doc/$install_name" \
  "$deb_root/usr/share/icons/hicolor/512x512/apps"
cp -a "$publish_dir/." "$deb_root/opt/$install_name/"
if [[ "$edition" == "complete" ]]; then
  sed -e 's/^Name=截屏释义$/Name=截屏释义 完全版/' -e 's/^Name\[en\]=Screen Insight$/Name[en]=Screen Insight Complete/' \
      -e 's/^Exec=pingyi/Exec=pingyi-complete/' \
      -e 's/^Icon=pingyi$/Icon=pingyi-complete/' \
      "$project_root/packaging/linux/pingyi.desktop" > "$deb_root/usr/share/applications/$desktop_name"
fi
cp "$project_root/src/PingYi.App/Assets/screen-insight-icon-512.png" \
  "$deb_root/usr/share/icons/hicolor/512x512/apps/$install_name.png"
cp "$project_root/LICENSE" "$deb_root/usr/share/doc/$install_name/copyright"
ln -s "/opt/$install_name/PingYi.App" "$deb_root/usr/bin/$install_name"
sed -e "s/@VERSION@/$version/g" -e "s/@PACKAGE@/$package_name/g" \
  "$project_root/packaging/linux/control" > "$deb_root/DEBIAN/control"

dpkg-deb --root-owner-group --build "$deb_root" "$project_root/artifacts/$archive_prefix-$version-linux-x64.deb"
echo "Release files are under $project_root/artifacts"
