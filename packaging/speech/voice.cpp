#include "qwen.h"
#ifdef _WIN32
#define EXPORT extern "C" __declspec(dllexport)
#else
#define EXPORT extern "C" __attribute__((visibility("default")))
#endif

static void quiet(qt_log_level, const char *, void *) {}
EXPORT qt_context *py_voice_open(const char *model, const char *codec) {
    qt_log_set(quiet, nullptr);
    qt_init_params init{};
    qt_init_default_params(&init);
    init.talker_path = model;
    init.codec_path = codec;
    init.device = "CPU";
    return qt_init(&init);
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
