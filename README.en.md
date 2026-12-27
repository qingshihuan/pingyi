# Screen Insight

[简体中文](README.md) · English

A Windows / Ubuntu desktop tool for screenshot recognition, translation, image description and local QR decoding. **Recognition and translation share one current multimodal model.** Image description and prompt reconstruction use the same selection.

[Download the dictation release](https://github.com/qingshihuan/pingyi/releases/latest) · [v0.11.3 changes](CHANGELOG.md#0113--2026-12-27) · [v0.10.5 without speech](https://github.com/qingshihuan/pingyi/releases/tag/v0.10.5)

Windows displays raw pixels first and encodes the selected region after selection. See the [capture performance report](docs/CAPTURE_PERFORMANCE.md) for three-monitor measurements, limitations and post-selection timing.

## Current model architecture

Only a model verified for **image input and text output** can be selected. A model appearing in an API catalog is not evidence of vision support. Text-only and unverified models remain manageable but cannot become the current model. Requests never silently fall back to another model or cloud service.

PaddleOCR, Baidu Cloud OCR, Google Cloud Vision, traditional OCR configuration and dependencies, the Python/Argos translation engine, and lightweight mode have been removed. There is no traditional OCR pre-pass, correction chain or offline translation fallback. Existing downloaded files are left on disk for rollback; new packages do not include them.

## Setup

Choose a local translation model or connect a local or cloud API. The optional **Speech** step follows verification and saving of the current translation model. Use **Model setup** on the home screen to run setup again.

For an existing API, follow these steps.

1. Open Settings → **API models** to manage cloud HTTPS services and existing local API services such as Ollama / LM Studio in one list. Each service retains a separate key and model catalog.
2. Fetch model IDs or enter one manually. Run **Test text** and **Test vision**. Tests send synthetic content only; a remote service may charge for them. The vision challenge is random and its answer appears only in the image.
3. Select the verified model under **Current model**, then **Save and apply**. The same selection serves all model tasks.

Settings has five sections: **Current model, API models, Local models, Hotkeys, General**. Local and cloud API profiles share one editor while retaining their IDs, capability evidence and credential references. Loading settings or fetching a model list does not select a model or start inference. App-owned setup verifies both capabilities before making the model current.

Choose a model in the setup wizard or under **Local models**. **Download and use** retrieves missing components. Existing files can be verified or resumed. Recognition and translation tests must pass before switching. Cancelling keeps the previous configuration and preserves other form drafts.

Translation weights, vision projectors and speech weights use **ModelScope** first. Downloads switch to **Hugging Face** after a 15-second connection or read timeout, an average below 256 KiB/s over a 20-second window, a transfer error or an integrity failure. Identical files resume at the saved offset. If the mirror also fails, the app retries ModelScope once without the speed threshold. Cancel stops all retries and preserves partial files. App and runtime updates have separate sources.

**Settings → Local models → Local presets** shows the translation model, runtime, GPU, dictation and read-aloud packs, voice and speed. Open **Voice settings** to change speech preferences. Editing the translation model or device leaves the saved values visible until you apply the changes successfully.

Under **Runtime**, automatic selection prefers a compatible GPU with CPU fallback. The preset shows detected candidates. Check **Runtime status** for the device actually in use. If a saved GPU no longer matches the inventory, the preset shows “Check device”. **Reset to auto** clears both preferences before applying. **Advanced settings** contains runtime updates, switching, GPU refresh and download relays. See [runtime downloads](docs/RUNTIME_DOWNLOADS.md).

| Use case | Local model | Initial download |
| --- | --- | --- |
| CPU or limited VRAM, short passages | Qwen3.5 0.8B Q4. Check fine print and numbers. | 0.69 GiB |
| Everyday recognition and translation | Qwen3.5 2B Q4, the default for first-time setup | 1.82 GiB |

Sizes include the vision projector. Memory usage depends on the context, selection and hardware. Files from retired managed models stay on disk. Choose and verify a replacement if necessary. External API models are unaffected. Settings reads file metadata, while setup and cold start verify file contents. A complete partial download can be recovered offline. The downloader retries an invalid range once.

### In-app updates

In **General → Software updates** or the tray menu, check for updates and select **Download and restart**. After one manual upgrade from v0.10.4 or earlier, the app can download a full portable package from the [official stable release](https://github.com/qingshihuan/pingyi/releases/latest) and verify its size, SHA-256, version and runtime files. Startup checks are optional and fetch metadata only.

Windows and Ubuntu x64 keep the original launcher. The new version runs from the user's `app-updates` folder and becomes active only after initialization. A failed download, verification or first launch leaves the prior version available. Models, settings and system package records are retained. For elevated processes or releases without a suitable package and checksum, use the release page.

Manually configured loopback services that passed both capability tests can use the selected model when discovery returns 404 or 405. Other failures still stop the request. The hidden model count includes local and cloud API profiles.

### Optional speech setup

Choose dictation and reading independently. Saved preferences take priority, followed by compatible installed packs. The download estimate excludes installed packs and resumable bytes. Selecting the recommendation changes only the choices. Confirm the download to install. **Skip and start** stays visible, including during installation. Skipping or closing stops pending work, keeps reusable files, and preserves the verified model and previous speech preferences. Setup never opens the microphone. Change either choice later in **General**.

Model suggestions leave room for CPU fallback. Recommendations use the translation device actually selected after verification, logical CPU threads, available memory and AVX2 support. With dedicated GPU translation, the suggested minimums for Qwen3-ASR are 8 threads and 4 GiB free. For Qwen3-TTS Q4 they are 12 threads and 6 GiB free, with AVX2 required. With CPU translation, shared graphics, API or unknown hardware, the recommendation allows 2 extra threads and 1 GiB more headroom for each. Otherwise it suggests X-ASR or MeloTTS respectively. These are suggestions, and the user can change the supported selections. CPUs without AVX2 cannot select Qwen3-TTS.

## Text input, dictation and reading aloud

Use **Preview** in voice settings to hear the selected voice and speed before saving.

Choose **Type / Speak** on the home screen or **Type or dictate** in the tray. Type, paste or edit OCR text. Enter inserts a new line. Ctrl+Enter or **Translate** submits the current text. Editing stops playback and clears the previous translation.

The optional speech step and **Local models → Voice settings** each offer separate dictation and reading devices. Opening the settings probes compatible processors without opening a microphone or loading models. Use **Detect again** after changing drivers or hardware.

- **Qwen3-ASR GGUF** shares the installed llama.cpp runtime and GPU inventory with translation. Choose CPU, Vulkan, or a detected device from an installed CUDA or ROCm backend. A separate loopback process runs only for the dictation session. Finishing or cancelling releases it without unloading translation. Audio stays local even with a cloud translation profile.
- **Auto** follows the active or saved translation device when possible. Qwen3-TTS uses its own CPU or Vulkan engine and prefers a unique match for the translation GPU. X-ASR favors CPU at four or more logical threads, MeloTTS and legacy Qwen3-ASR ONNX at twelve. Those three also support DirectML on Windows and use CPU on Ubuntu.
- **Prefer GPU** chooses independently of translation. Automatic modes check free dedicated memory. Qwen3-ASR GGUF needs at least 2 GiB, Qwen3-TTS and legacy Qwen3-ASR ONNX 3 GiB, X-ASR and MeloTTS 1.5 GiB. An unsuitable or unavailable GPU can trigger a CPU fallback before recording or playback begins. **CPU only** and manual GPU selections stay pinned. Reselect a missing GPU before continuing.
- Open **Voice** beside **Pin** at the top right of the text translation or results window, or go to **General → Dictation and read-aloud settings**. Install the packs you need and save. Keyboard input requires no speech downloads. Choose X-ASR 480 ms INT8 (128 MiB, streaming Chinese and English) or Qwen3-ASR 0.6B GGUF (666 MiB for the Q4 model and Q8 audio projector). Existing ONNX users can continue offline. The legacy files and resumable downloads remain separate. For reading, choose MeloTTS (159 MiB) or Qwen3-TTS 0.6B CustomVoice Q4 (820 MiB of weights, AVX2, nine voices and ten languages).

**On-demand Qwen3-TTS engine.** Only installing this pack triggers a GitHub Release component download. The CPU and Vulkan libraries share a small ZIP, about 13.4 MiB in the Windows test build. The desktop manifest pins the size and SHA-256 of the archive and its contents. Existing weights and matching components are reused. For offline installation, place the matching `PingYi-QwenTTS-<version>-<rid>.zip` next to the app or in `speech-runtime` under the app data directory, then select Install. Use `win-x64` or `linux-x64` as appropriate. Missing model weights require a separate download. See the [speech runtime notes](docs/SPEECH_RUNTIME.md) for the validation results.

Click **Dictate**, wait for **Listening**, then speak into your default microphone. **Finish** inserts at the caret or replaces the selection. Escape cancels. Sessions stop after silence or 60 seconds. Check the text before translating. Remote translation requires separate approval each time and only sends text. No audio, transcript or translation history is saved.

- **Read source text on demand.** Select a word or passage and click **Read** beside **Source**, or leave it unselected to hear the whole text. This works with typed, pasted, dictated and recognized text before, during or after translation, including when translation fails. Reading never submits a translation. Local language detection uses the surrounding text and available language hints. Short words can be ambiguous.
- **Play completed translations automatically.** This defaults to on for a saved, enabled and installed voice model. Clear **Automatically read translations aloud** under **Voice** and save to keep both buttons manual. First-run setup also offers **Auto-read translations**. Missing models, unsupported languages and empty or incomplete translations skip automatic playback.
- Pause, resume or stop on the active side, or click **Read** on the other side to switch. If the source is playing when translation finishes, the translation waits until the source finishes. Stopping, editing, hiding or minimizing cancels queued playback. Changing Qwen3-TTS playback speed also changes pitch. Ubuntu needs PulseAudio compatibility or ALSA.

## Capture and privacy

The **Dictation** card shows the selected pack’s readiness, resumable downloads and active dictation. Open **View details → Voice settings** to configure it. Home and runtime details check local state every two seconds while visible without opening the microphone. API “Verified” means saved image/text capability evidence, not a live connectivity or quota check. Status refresh does not call APIs, download or start models, or overwrite setting drafts.

Use the main capture button, `Ctrl+Alt+D` on Windows, or `Ctrl+Shift+D` on Linux X11. Hotkeys can be recorded or edited under Hotkeys. Wayland uses the system screenshot portal and requires a desktop-managed global shortcut; see [Linux capture](docs/LINUX_CAPTURE.md).

Automatic capture checks for QR codes locally. A successful scan displays decoded codes immediately. A normal scan with no codes proceeds to recognition and translation. A failed or timed-out scan pauses without sending the selection. Retry or choose another task manually. QR decoding works without a model. Other tasks offer settings and retry in the result window.

When a model reports truncated OCR, translation pauses. Truncated translations remain available with a separate warning. Copying partial output keeps the warning out of the copied text. Translation instructions ask the model to preserve content already in the target language.

Remote transfer dialogs offer Cancel, Allow once, and Allow and remember. Remembered approval survives restart and covers desktop screenshot recognition, translation and image analysis only for the same service, address, protocol and model. New destinations require confirmation. Clear approvals under General → Reset remote transfer prompts. Only destination digests are added to existing local settings, without keys, screenshots or text; browser-extension consent remains separate.

Screenshots and results stay in memory. Cloud requests send the selected content to the chosen service, which may charge and apply its own retention policy. Local inference sends content only to the configured loopback service. Downloads and explicit update checks require networking; normal local inference does not require a cloud API.

## Configuration and API keys

The existing local storage mechanism is retained: Windows uses existing DPAPI files; Linux uses the existing Secret Service integration with its memory-only fallback. No new mandatory credential manager is introduced. Private configuration, secret directories and migration backups are ignored by Git. Keys are never embedded in README examples, release artifacts or request error messages.

Schema 16 preserves service IDs, destination-scoped keys, language and shortcuts. Before the first save, the original file is copied once to `settings.json.pre-v16.bak`; an existing backup is never overwritten. Conflicting or unverified legacy routes require explicit model selection. No local key, external server or downloaded model is deleted automatically. See [migration and rollback](docs/CONFIGURATION_MIGRATION.md).

The current Complete edition retains its existing data directories (`%LOCALAPPDATA%/PingYiComplete` or XDG `pingyi-complete`); historical Standard data stays in its separate directory and is not automatically merged. Exit the app and back up configuration and secrets before upgrading. `PINGYI_CONFIG_DIR` can isolate a development test session without using your normal configuration.

## Build and verify

The packaging scripts build native speech libraries with Python 3.12+, CMake and a C/C++ compiler. For a local debug build run `python scripts/build-speech.py src/PingYi.App/bin/Debug/net10.0` after building. Append `--vulkan` to that command to build the separate Vulkan voice library. On Windows also run `python scripts/build-speech-dml.py src/PingYi.App/bin/Debug/net10.0` for DirectML. When `VULKAN_SDK` is unset, the build downloads and verifies a pinned SDK for the build only.

.NET 10 SDK is required. Python is needed only for development/release checks, not application inference.

```powershell
dotnet restore PingYi.slnx
dotnet build PingYi.slnx -c Release
dotnet test PingYi.slnx -c Release
python -m unittest discover -s scripts -p "test_*.py"
python scripts/audit-secrets.py
```

The last command audits actual staged bytes. After committing, run `python scripts/audit-secrets.py --ref HEAD` before pushing. Release scripts audit unpacked output and reject retired engines, traditional OCR libraries and private configuration. Bundled .NET, llama.cpp CPU/Vulkan and license files remain; model weights are downloaded only on explicit request.

Windows packaging: prepare llama.cpp with `python scripts/prepare-llama-runtime.py --runtime win-x64 --destination artifacts/llama-runtime/win-x64`, then run `scripts/publish.ps1 -Version <version> -LlamaRuntimeSource artifacts/llama-runtime/win-x64`. Linux packaging uses `PINGYI_LLAMA_RUNTIME_SOURCE` and `bash scripts/publish.sh <version>`. These commands create local artifacts, not GitHub releases.

## Documentation

[Architecture](docs/ARCHITECTURE.md) · [Settings guide](docs/CONFIGURATION_CENTER.md) · [API protocols](docs/THIRD_PARTY_API.md) · [Migration](docs/CONFIGURATION_MIGRATION.md) · [Changelog](CHANGELOG.md) · [Backend management](docs/RUNTIME_SWITCHING.md) · [Browser extension](docs/BROWSER_EXTENSION.md) · [Third-party licenses](THIRD_PARTY_NOTICES.md)

## Historical videos

The following v0.7.0 videos are retained as historical material. Their mode choices, settings layout and traditional OCR behavior do not describe the current architecture.

<!-- screen-insight-videos:start -->
## Download the product and setup videos

**One-click local model setup turns screenshot translation, image description and reference prompts into desktop actions. QR codes use a separate local decoder, not the model.**

| Product introduction · 60 seconds | First-run guide · 1 minute 50 seconds |
| --- | --- |
| [![Product introduction](docs/videos/intro-poster.jpg)](https://github.com/qingshihuan/pingyi/raw/refs/heads/main/docs/videos/screen-insight-intro-zh-CN.mp4) | [![First-run guide](docs/videos/setup-poster.jpg)](https://github.com/qingshihuan/pingyi/raw/refs/heads/main/docs/videos/screen-insight-setup-zh-CN.mp4) |
| [Download introduction MP4](https://github.com/qingshihuan/pingyi/raw/refs/heads/main/docs/videos/screen-insight-intro-zh-CN.mp4) | [Download setup MP4](https://github.com/qingshihuan/pingyi/raw/refs/heads/main/docs/videos/screen-insight-setup-zh-CN.mp4) |

**Click a cover or download link to save the MP4, then open it in a local video player. The GitHub file preview is not an online player for these videos; its file-size warning does not mean the video is damaged.**

Made with Remotion: 1080p/30fps, Chinese captions and an original instrumental score, no voiceover. Native v0.7.0 UI with authored synthetic examples; process animations are not performance measurements. [Downloads, playback instructions and source](docs/videos/README.md) · [Windows upgrade and restart guidance](docs/WINDOWS_UPGRADE.md)

<!-- screen-insight-videos:end -->
