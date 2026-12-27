# Changelog

## 0.11.3 — 2026-12-27

- Select a word or passage in the source text and click **Read**, or listen to the entire text before translating. **Voice** is now next to **Pin** on Windows and Ubuntu.
- Complete translations play automatically when a compatible voice model is configured and enabled. Turn off **Automatically read translations aloud** in Voice settings to keep manual playback. If the source is playing, the translation waits for it to finish.
- Qwen3-ASR 0.6B GGUF shares the translation llama.cpp runtime and GPU inventory. Existing ONNX selections and partial downloads are preserved. The new model and audio projector total about 666 MiB.
- View model, backend, device and voice choices in **Local models**. Choose devices separately for dictation and playback. Qwen3-TTS keeps its nine voices and downloads its CPU and Vulkan engine on demand. The optional Windows and Linux components are verified against the matching desktop package.

## 0.11.2 — 2026-12-27

- Windows and Ubuntu now show **Dictation** on the home screen and in runtime details. Check pack availability and live activity, or open **Voice settings** directly. Refreshing never starts the microphone.
- Translation and speech downloads try ModelScope first. A 15-second connection or read timeout, an average below 256 KiB/s over 20 seconds, or a download or integrity failure triggers a switch to Hugging Face. Matching files resume across sources and must pass SHA-256 verification.
- New Qwen3-ASR downloads use six files totaling about 941 MiB. Existing installations remain usable. The app first tries to resume legacy archives on ModelScope. If it switches to separate files, compressed bytes cannot be reused.

## 0.11.1 — 2026-12-27

- Choose dictation and read-aloud models independently after a verified local or API translation setup. Skip at any time, including during downloads. Existing installations can reopen the wizard from **Model setup**.
- See suggested speech packs based on the active translation device, available memory, CPU threads and AVX2 support. Compatible installed packs and saved preferences take priority.
- Check the remaining download size before installing. Retry missing packs without replacing the translation model or discarding resumable files.
- Windows and Ubuntu x64 ship the same setup flow. The Linux desktop entry includes speech search terms. [v0.10.5 without speech](https://github.com/qingshihuan/pingyi/releases/tag/v0.10.5) remains available.

## 0.11.0 — 2026-12-20

- Type or paste text without a screenshot, edit recognized text and translate with Ctrl+Enter. Remote text submissions prompt once per request.
- Dictate with X-ASR or Qwen3-ASR and read complete translations with MeloTTS or Qwen3-TTS. Optional CPU packs download separately. Audio and transcripts stay in memory.
- Windows and Ubuntu retain the existing translation model selection, settings and update path. [v0.10.5 without speech](https://github.com/qingshihuan/pingyi/releases/tag/v0.10.5) remains available.

## 0.10.5 — 2026-12-13

- Choose Qwen3.5 2B Q4 or 0.8B Q4 in the redesigned first-run and local model settings. The selected model, runtime and GPU are verified together. Keep existing model files and API profiles when migrating.
- Check for stable GitHub releases in General settings or from the tray. Confirm a verified, per-user update and restart once. Keep the installed launcher and the previous version for recovery. Startup checks remain opt-in.
- Windows and Ubuntu users on v0.10.4 or older need one manual upgrade. Ubuntu portable archives preserve executable permissions for the desktop launcher and both bundled backends.

## 0.10.4 — 2026-12-13

- Stop automatic processing on a QR decoder failure or timeout. Reuse successful results immediately and allow a manual task change on the same selection.
- Show partial OCR and translation results with warnings. Stop before translating truncated source text. Offer settings and retry when a model is missing.
- Verify completed partial files before resuming, check HTTP ranges and recover from rejected offsets. Opening settings reads file metadata. Installation and cold start still verify file contents.
- Support verified local endpoints without a model list, count pending models across both service types and keep unsaved key edits on language changes.
- Update the built-in CPU and Vulkan runtime and the offline fallback catalog to llama.cpp b12977. Offer optional Qwen3.5 0.8B and 9B Q4 models alongside the 2B Q4 default. Ask the model to preserve text already in the target language.
- Add timing-only diagnostics for post-selection processing. Keep the local bridge and existing approval and credential storage.

## 0.10.3 — 2026-11-19

- Add the Google Gemini API preset, explain hidden unverified models and preserve unsaved API key edits when changing languages. See the [release notes](docs/releases/v0.10.3.md).

## 0.10.2 — 2026-11-05 — documentation and release maintenance

- Improve release packaging and verify final artifacts before publication.
- Preserve source and package secret scans, dependency/license checks, SHA-256 checksums and verification before publication. No application behavior, local configuration or API Key storage changes.


## 0.10.1 — 2026-11-05 — original version naming

- Rebuild the verified screenshot performance improvements with `0.10.1` in the application version and package filenames, and use the original release title `截屏释义 v0.10.1`.
- Creating a tag for an already published release no longer starts a second build that could replace its verified assets.

## 0.10.1-unsigned.3 — 2026-11-05 — screenshot performance preview

- Windows capture now displays fresh opaque BGRA pixels without whole-desktop or per-monitor PNG round trips; only the selected region is encoded on a worker. Use a synchronized DIB capture, shared stride-aware monitor views, synthetic startup resource warmup and one overlay activation per session. Native HWND hide confirmation plus DWM replaces Windows fixed sleeps/dispatcher drains; Linux synchronization remains unchanged.
- Add operation-scoped metadata timing from actual hotkey/button entry through first rendered batch and input readiness, plus an opt-in native benchmark and lifecycle/DPI/freshness checks. The three-monitor workstation measured render P50/P95 193/233ms versus 1650/1801ms before; this is a software-triggered capture-path measurement, not verified physical hotkey latency. See `docs/CAPTURE_PERFORMANCE.md` for the full evidence and limits.
- Publish after verifying the final draft assets. No settings/key migration is introduced.

## 0.10.0 — 2026-11-05 — unified multimodal model refactor

### Changed

- Desktop capture and image-analysis dialogs now offer “Allow and remember”. Approval survives restart for the same service, endpoint, protocol and model; General settings can restore prompts without losing drafts. Existing one-time approval/cancellation and independent browser-extension consent remain available. Schema 16 gains only optional destination digests; key storage and capture-history behavior are unchanged.
- Home and runtime details now refresh on saved configuration changes and poll passive local state while visible. Runtime starts/stops invalidate cached model evidence, overlapping refresh requests are retained, and unchanged polls preserve operation messages and detail controls. Saved API capability evidence is shown as blue “Verified”, separately from local availability and live connectivity.
- The setup wizard now exposes the same one-click automatic local setup as Local models. Manual model/runtime choices remain expandable; progress, cancellation and failure retry stay in the wizard, which completes only after verified configuration is saved. Opening the wizard does not start downloads.
- Local models now has a one-click detect-and-configure action covering hardware, installed runtime checks, model reuse/download, vision/text verification and selection of the verified current model. Automatic GPU inference verification failures retry on CPU before saving. It is cancellable, retains unrelated setting/key drafts, and restores a previously running model if setup fails.
- Verified the official runtime download resolver against llama.cpp v0.9.0 / b12110 metadata for all Windows/Ubuntu CPU, Vulkan, CUDA 12/13 and ROCm packages. The bundled runtime and offline fallback remain b11146; online downloads resolve the latest stable release.
- Automatic runtime switching now probes installed candidates through CPU when GPU probes fail, and retains Auto during model loading so GPU startup failures can fall back to CPU. Resetting to Automatic also clears a saved GPU pin. Existing saved choices remain unchanged until explicitly applied.
- Automatic detection is now the default runtime backend and the first dropdown option. Saved backend/device choices are retained; missing or invalid backend settings use Auto. The reset action and Chinese/English guidance follow the new default.
- Local API endpoint presets (llama.cpp, Ollama, LM Studio and vLLM) now show a localized “Local” suffix to distinguish them from cloud presets. Endpoint URLs and model IDs are unchanged.
- Translation and screenshot recognition share a single current multimodal model. Image description and prompt reconstruction use the same selection.
- Current models must have verified image-input and text-output capabilities. Text-only models and catalog-only entries cannot be selected.
- Settings now has Current model, API models, Local models, Hotkeys and General sections. API models combines existing local and cloud endpoints in one editor; Local models is the separate built-in deployment/runtime/GPU feature.
- Preserve schema 16, service IDs, model capability evidence and scoped keys when combining the API editor. Existing local API services appear on the API status card rather than the built-in deployment card.
- Vision capability checks use random synthetic images without putting the answer in the text prompt.
- Schema 16 migrates services and preserves local keys, language and hotkeys. The first save creates a non-overwriting original-byte backup; ambiguous legacy task routes require selection. Old downloads and keys are not automatically deleted.
- Retain existing local key storage. Ignore private config and backups; audit staged content, committed trees and unpacked releases without printing secret values.

### Removed

- PaddleOCR / ONNX, Baidu Cloud OCR, Google Cloud Vision and traditional OCR configuration, code, installers, dependencies and tests specific to those retired engines.
- Lightweight mode, per-task model routing, OCR correction chains and translation fallback.
- Argos / CTranslate2 / Python inference host and offline baseline model packaging.
- Automatic text probing with traditional OCR. Automatic capture now tries local QR decoding, then uses the current model for text recognition and translation.

### Documentation

- Updated Chinese/English READMEs, settings/API/migration guides, architecture, contributor/security guidance and third-party notices.
- Earlier videos and release notes remain historical material and do not describe the new settings/model behavior.

Release packaging no longer passes retired offline-model arguments and audits source trees as well as unpacked assets. See the [v0.10.0 release notes](docs/releases/v0.10.0.md) for downloads, compatibility changes and upgrade guidance.

Earlier version details are retained in [release notes](docs/releases/).
