# Third-party notices

Screen Insight (截屏释义, formerly PingYi) is MIT licensed. This notice covers v0.11.2. Earlier releases have their own package manifests.


## Shipped components

The development capture optimization uses the existing Avalonia/SkiaSharp packages and Windows GDI/DWM system APIs. It adds no third-party capture library or model dependency. Startup warmup renders synthetic pixels only; desktop images remain in memory. See [capture performance and ownership](docs/CAPTURE_PERFORMANCE.md).

- Avalonia 12.1.1, Avalonia.Desktop, Fluent and Inter font integration: MIT; Inter font: SIL Open Font License 1.1.
- SkiaSharp 3.119.4 and transitive native graphics components: the licenses and upstream notices supplied by their NuGet packages.
- ZXing.Net 0.16.11 for local QR decoding: Apache-2.0.
- .NET 10 and System.Security.Cryptography.ProtectedData: the exact runtime/package license and third-party notices included with the build.
- [llama.cpp v1.1.1](https://github.com/ggml-org/llama.cpp/releases/tag/v1.1.1) uses the upstream [b12977 build](https://github.com/ggml-org/llama.cpp/releases/tag/b12977) under MIT. The [shared runtime catalog](packaging/llama-runtime.json) pins the CPU and Vulkan packages and the optional backend downloads.
- LLVM OpenMP, when present: Apache-2.0 with LLVM exception. GNU libgomp, when present: GPL-3.0 with GCC Runtime Library Exception 3.1. The collector includes these only when the corresponding native binaries are present; Linux packages may rely on the system libgomp1 dependency.

- [sherpa-onnx 2.0.4](https://github.com/k2-fsa/sherpa-onnx) (Apache-2.0) includes CPU [ONNX Runtime](https://github.com/microsoft/onnxruntime) (MIT) for X-ASR, legacy Qwen3-ASR ONNX and MeloTTS. The release audit checks the exact platform CPU library digest. Windows also contains an isolated build of the sherpa-onnx C API modified for DXGI device selection and hybrid ASR decoding, [ONNX Runtime DirectML 1.24.4](https://www.nuget.org/packages/Microsoft.ML.OnnxRuntime.DirectML/1.24.4) (MIT) and [Microsoft DirectML 1.15.4](https://www.nuget.org/packages/Microsoft.AI.DirectML/1.15.4) under the Microsoft DirectML license. See [build changes](scripts/build-speech-dml.py) and the license and notice files in `speech-dml/`. SharpZipLib 1.4.2 (MIT) decompresses voice packs.
- [miniaudio 0.11.26](https://github.com/mackron/miniaudio/tree/0.11.26) provides audio I/O under the supplied public domain or MIT No Attribution terms.
- [qwentts.cpp](https://github.com/ServeurpersoCom/qwentts.cpp/tree/f7e9ad57e01b2fb6a3f55785d683e09a19cc0153) and [ggml](https://github.com/ServeurpersoCom/ggml/tree/9b044a1dabb929ba14444fab3fdff5ddebe067ee) use MIT licenses. The separately downloadable Qwen3-TTS component includes CPU and Vulkan builds and carries the qwentts.cpp, ggml and application licenses. Both builds disable plugin scanning. The [LunarG Vulkan SDK](https://vulkan.lunarg.com/) is used at build time. The Vulkan loader comes from the system. See [pinned inputs and build options](scripts/build-speech.py).

The retired OCR and translation runtimes and their model bundles remain excluded.

Release builds reject retired engines and NVIDIA CUDA/cuDNN/Torch binaries. Optional runtimes downloaded later at the user's explicit request are separate from bundled release contents and retain their upstream licenses.

Automatic backend detection is the default selection and uses CPU as the fallback when GPU backends are unusable. This preference does not add bundled GPU dependencies; the package still includes CPU/Vulkan only, and optional backends retain their existing installation and license requirements.

One-click local setup in both the setup wizard and Local models reuses installed runtimes and configured models, downloading missing components only after the user starts setup. It uses the same pinned model hashes and official runtime digest checks. The source/version audit is documented in [runtime downloads](docs/RUNTIME_DOWNLOADS.md); these UI entry points do not replace the bundled runtime or add dependencies.

Application updates use the GitHub Releases API and the existing .NET archive and SHA-256 libraries. Updated Complete packages carry their own license bundle. No third-party updater is embedded.

## User-downloaded models and services

The Voice settings button in the window header uses the application's existing Avalonia controls and settings icon. Manual source reading and automatic translation playback use the same user-selected local MeloTTS or Qwen3-TTS engine. Source language detection uses the application's existing local text processing. These features add no third-party libraries or services.

The optional first-run speech setup uses the desktop speech model catalog. The Qwen3-TTS native engine has a separate release manifest. Recommendations reuse the verified translation device and local CPU and memory information from .NET, Windows or Linux. Hardware information remains on the device. The desktop package contains no model weights.

Speech weights are optional downloads. [X-ASR](https://huggingface.co/GilgameshWind/X-ASR-zh-en) and [Qwen3-ASR](https://huggingface.co/Qwen/Qwen3-ASR-0.6B) use Apache-2.0. [MeloTTS](https://github.com/myshell-ai/MeloTTS) supplies an MIT license. The X-ASR and MeloTTS archives match the original [sherpa-onnx releases](https://github.com/k2-fsa/sherpa-onnx/releases). Qwen3-ASR GGUF uses the [Q4_K_M decoder and Q8_0 audio projector](https://huggingface.co/hunter87/Qwen3-ASR-0.6B-GGUF/tree/0290a84b18cb77b31b818eae86f53f906053e301) with an identical [ModelScope mirror](https://modelscope.cn/models/wen14778591/Qwen3-ASR-0.6B-GGUF). Both are loaded by the existing llama.cpp runtime. Legacy Qwen3-ASR ONNX uses six individually pinned files matching the contents of the original archive. Unfinished downloads from prior versions may still use the original archive format. [Qwen3-TTS CustomVoice](https://huggingface.co/Qwen/Qwen3-TTS-12Hz-0.6B-CustomVoice) uses Apache-2.0. The optional [GGUF conversion](https://huggingface.co/Serveurperso/Qwen3-TTS-GGUF/tree/b7ee2e8c7459c3bea99da23e3d178125a7d1713c) supplies the talker and audio tokenizer. See the [download manifest](src/PingYi.Infrastructure/Speech/SpeechPackages.cs) for URLs, hashes and selected files.

Optional [Qwen3.5 0.8B](https://huggingface.co/Qwen/Qwen3.5-0.8B) and [2B](https://huggingface.co/Qwen/Qwen3.5-2B) Q4 models use Apache-2.0. The app downloads the selected Unsloth GGUF weights and matching vision projector separately. The 2B Q4 package remains the default for new installations. The Local presets summary uses existing settings and local device and package metadata. Viewing the summary does not download any model weights.

Translation and speech model weights use pinned ModelScope revisions first and pinned Hugging Face revisions as a fallback. Community mirrors supply only the files. The app checks expected lengths and SHA-256 values from the [translation catalog](src/PingYi.Core/ManagedMultimodalModels.cs) and the [speech catalog](src/PingYi.Infrastructure/Speech/SpeechPackages.cs). Local models → Model files and source lists the selected package and its license. Model weights and remote service credentials are not included in releases. Users should review the applicable model/service terms. Capability verification is not a quality, performance or legal-use guarantee.

Built-in local deployment remains separate from API model management. The unified local/cloud API editor adds no bundled third-party runtime or new dependency; external services retain their own licenses and process ownership.

## Desktop integration

Optional remembered desktop transfer approval uses .NET SHA-256 and the existing local settings store. It adds no third-party dependency, credential storage or capture history; service terms still apply, and browser-extension approval remains independent.

Automatic runtime status refresh uses local configuration, file metadata and owned-process state only. It adds no dependency or background API inference; saved API capability evidence is displayed separately from live availability.

Windows capture/hotkeys and DPAPI use operating-system APIs. Linux X11 uses the system libX11 (MIT/X11); Wayland capture uses system GLib/GIO/GObject (LGPL-2.1-or-later) and the public XDG screenshot portal. These system libraries and portal backends are not copied into the app package.

The browser extension and native messaging bridge are repository MIT code. They bundle no analytics, credentials, third-party JavaScript or model weights. Existing repository branding and XAML artwork are retained; no Apple artwork, SF Symbols or San Francisco fonts are distributed.

## Development and historical media

Avalonia.Headless.XUnit 12.1.1, xUnit v3 3.2.2, xUnit v2, Microsoft.NET.Test.Sdk and the Visual Studio test runner are test-only dependencies. Python is used for repository/packaging checks only. CI fonts, PyGObject, Xvfb and other native test tools are not release assets.

Historical videos and their Remotion source remain under `docs/videos` and `media/remotion`; their source/asset attribution remains in those directories. They describe older UI and model behavior.

## Release license manifest

Every desktop release archive and installer contains `licenses/manifest.json`, a summary and full license/notice texts collected from exact NuGet packages, the self-contained .NET runtime, fonts and bundled native runtimes. Packaging fails if required text is missing, truncated or outside the license directory. This summary does not replace those full terms; upstream authors retain their rights.
