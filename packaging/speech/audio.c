/* Single-producer, single-consumer ring. The device callback never waits for
 * inference and never calls managed code. No silent fallback to a null device. */
#define MA_NO_DECODING
#define MA_NO_ENCODING
#define MA_NO_RESOURCE_MANAGER
#define MA_NO_NODE_GRAPH
#define MA_NO_ENGINE
#define MA_NO_GENERATION
#define MA_NO_NULL
#define MA_NO_JACK
#define MA_NO_STDIO
#define MINIAUDIO_IMPLEMENTATION
#include "miniaudio.h"

#ifdef _WIN32
#define EXPORT __declspec(dllexport)
#else
#define EXPORT __attribute__((visibility("default")))
#endif

typedef struct {
    ma_device device;
    ma_pcm_rb buffer;
    ma_uint32 dropped;
} py_device;

static ma_uint32 transfer(py_device *d, float *samples, ma_uint32 count, int write) {
    ma_uint32 total = 0;
    while (total < count) {
        ma_uint32 n = count - total;
        void *region = NULL;
        ma_result status = write ? ma_pcm_rb_acquire_write(&d->buffer, &n, &region)
                                 : ma_pcm_rb_acquire_read(&d->buffer, &n, &region);
        if (status != MA_SUCCESS || n == 0) break;
        if (write) {
            memcpy(region, samples + total, n * sizeof(float));
            ma_pcm_rb_commit_write(&d->buffer, n);
        } else {
            memcpy(samples + total, region, n * sizeof(float));
            ma_pcm_rb_commit_read(&d->buffer, n);
        }
        total += n;
    }
    return total;
}

static void callback(ma_device *device, void *output, const void *input, ma_uint32 count) {
    py_device *d = device->pUserData;
    if (input && transfer(d, (float*)input, count, 1) != count)
        ma_atomic_exchange_32(&d->dropped, 1);
    if (output) {
        ma_uint32 n = transfer(d, (float*)output, count, 0);
        memset((float*)output + n, 0, (count - n) * sizeof(float));
    }
}
EXPORT void *py_open(int capture, int hz) {
    py_device *d = calloc(1, sizeof(*d));
    if (!d) return NULL;
    ma_device_config cfg = ma_device_config_init(capture ? ma_device_type_capture : ma_device_type_playback);
    cfg.capture.format = cfg.playback.format = ma_format_f32;
    cfg.capture.channels = cfg.playback.channels = 1;
    cfg.sampleRate = hz;
    cfg.periodSizeInMilliseconds = 20;
    cfg.dataCallback = callback;
    cfg.pUserData = d;
    if (ma_pcm_rb_init(ma_format_f32, 1, capture ? hz * 3 : hz / 6, NULL, NULL, &d->buffer) != MA_SUCCESS)
        goto failed;
    if (ma_device_init(NULL, &cfg, &d->device) != MA_SUCCESS) goto free_buffer;
    if (ma_device_start(&d->device) == MA_SUCCESS) return d;
    ma_device_uninit(&d->device);
free_buffer:
    ma_pcm_rb_uninit(&d->buffer);
failed:
    free(d);
    return NULL;
}
EXPORT int py_transfer(py_device *d, float *samples, int count, int write) {
    if (!ma_device_is_started(&d->device) || ma_atomic_load_32(&d->dropped)) return -1;
    return (int)transfer(d, samples, count, write);
}
EXPORT int py_pending(py_device *d) {
    return ma_device_is_started(&d->device) ? (int)ma_pcm_rb_available_read(&d->buffer) : -1;
}
EXPORT void py_close(py_device *d) {
    ma_device_uninit(&d->device);
    ma_pcm_rb_uninit(&d->buffer);
    free(d);
}
