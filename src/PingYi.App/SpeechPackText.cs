using PingYi.Core;
using static PingYi.App.CaptureUiText;

namespace PingYi.App;

internal static class SpeechPackText
{
    internal static string Source(ISpeechProvider provider) => provider.UsingHuggingFace
        ? "Hugging Face" : Pick("魔搭", "ModelScope");

    internal static string Size(long bytes) => bytes is > 0 and < 1048576 ? "<1 MiB"
        : FormattableString.Invariant($"{bytes / 1048576d:0} MiB");

    internal static string Name(SpeechPack pack) => pack switch
    {
        SpeechPack.XAsr => "X-ASR",
        SpeechPack.QwenAsr => "Qwen3-ASR",
        SpeechPack.Melo => "MeloTTS",
        SpeechPack.QwenTts => "Qwen3-TTS Q4",
        _ => throw new ArgumentOutOfRangeException(nameof(pack))
    };

    internal static string Describe(SpeechPack pack, SpeechPackInfo info, bool showInstalled = true)
    {
        var use = pack switch
        {
            SpeechPack.XAsr => Pick("中英实时", "ZH/EN live"),
            SpeechPack.Melo => Pick("中英女声", "ZH/EN"),
            _ => Pick("多语言", "Multilingual")
        };
        var state = showInstalled && info.Installed ? Pick("已安装", "Installed") : Size(info.TotalBytes);
        return $"{Name(pack)} · {use} · {state}";
    }

    internal static string Hardware(SpeechHardware hardware)
    {
        var source = hardware.Translation switch
        {
            TranslationLoad.DedicatedGpu => Pick("独显翻译", "GPU translation"),
            TranslationLoad.SharedGpu => Pick("共享显存", "Shared GPU"),
            TranslationLoad.Cpu => Pick("CPU 翻译", "CPU translation"),
            TranslationLoad.Api => Pick("API 翻译", "API translation"),
            _ => Pick("本地翻译", "Local translation")
        };
        var memory = hardware.AvailableMiB > 0
            ? Pick($"可用内存 {hardware.AvailableMiB / 1024d:0.#} GiB", $"{hardware.AvailableMiB / 1024d:0.#} GiB free")
            : Pick("可用内存未知", "Free memory unknown");
        var cpu = Pick($"{hardware.Threads} 个 CPU 线程", $"{hardware.Threads} CPU threads");
        var avx = hardware.SupportsAvx2 ? "AVX2" : Pick("无 AVX2", "No AVX2");
        return $"{source} · {cpu} · {memory} · {avx}";
    }
}
