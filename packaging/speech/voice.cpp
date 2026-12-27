#include "qwen.h"
#include "ggml-backend.h"
#include <cstdio>
#ifdef _WIN32
#define EXPORT extern "C" __declspec(dllexport)
#else
#define EXPORT extern "C" __attribute__((visibility("default")))
#endif

static void quiet(qt_log_level, const char *, void *) {}
EXPORT int py_voice_device(int index, char *name, char *description, char *pci,
                           size_t *available, size_t *total) {
    if (index < 0 || (size_t)index >= ggml_backend_dev_count()) return -1;
    ggml_backend_dev_props p{};
    ggml_backend_dev_get_props(ggml_backend_dev_get(index), &p);
    if (p.type != GGML_BACKEND_DEVICE_TYPE_GPU && p.type != GGML_BACKEND_DEVICE_TYPE_IGPU) return 0;
    std::snprintf(name, 64, "%s", p.name);
    std::snprintf(description, 256, "%s", p.description);
    std::snprintf(pci, 64, "%s", p.device_id ? p.device_id : "");
    *available = p.memory_free;
    *total = p.memory_total;
    return p.type == GGML_BACKEND_DEVICE_TYPE_GPU ? 1 : 2;
}
EXPORT qt_context *py_voice_open_device(const char *model, const char *codec, const char *device) {
    qt_log_set(quiet, nullptr);
    qt_init_params init{};
    qt_init_default_params(&init);
    init.talker_path = model;
    init.codec_path = codec;
    init.device = device;
    init.use_fa = false;
    init.clamp_fp16 = device[0] == 'V';
    return qt_init(&init);
}
EXPORT qt_context *py_voice_open(const char *model, const char *codec) {
    return py_voice_open_device(model, codec, "CPU");
}
EXPORT int py_voice_speak(qt_context *context, const char *text, const char *language,
                          const char *speaker, qt_audio_chunk_cb emit) {
    qt_tts_params p{};
    qt_tts_default_params(&p);
    p.text = text;
    p.lang = language;
    p.speaker = speaker;
    p.on_chunk = emit;
    p.seed = 42;
    p.max_new_tokens = 640;
    return qt_synthesize(context, &p, nullptr);
}
EXPORT void py_voice_close(qt_context *context) {
    qt_free(context);
}
