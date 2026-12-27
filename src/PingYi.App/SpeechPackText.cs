using PingYi.Core;
using static PingYi.App.CaptureUiText;

namespace PingYi.App;

internal static class SpeechPackText
{
    internal static SpeechPack[] DictationPacks(ISpeechProvider provider) =>
        provider.Options.Dictation == SpeechPack.QwenAsrOnnx || provider.Installed(SpeechPack.QwenAsrOnnx)
            ? [SpeechPack.XAsr, SpeechPack.QwenAsr, SpeechPack.QwenAsrOnnx]
            : [SpeechPack.XAsr, SpeechPack.QwenAsr];

    internal static string DownloadStatus(ISpeechProvider provider, SpeechPack pack, double fraction)
    {
        var runtime = pack == SpeechPack.QwenTts && provider.InstallingVoiceRuntime;
        var target = runtime ? Pick("朗读引擎", "voice engine") : Name(pack);
        if (fraction >= .95)
            return Pick($"正在校验并安装 {target}…", $"Verifying and installing {target}…");
        var source = runtime ? "GitHub" : provider.UsingHuggingFace ? "Hugging Face" : Pick("魔搭", "ModelScope");
        return Pick($"正在下载 {target}  {fraction / .95:P0}", $"Downloading {target}  {fraction / .95:P0}")
            + " · " + source;
    }

    internal static string RuntimeHint(SpeechPackInfo info) => info.VoiceRuntimeBytes > 0
        ? Pick($"含 GitHub 朗读组件（{Size(info.VoiceRuntimeBytes)}），安装后检测显卡。",
            $"Includes a {Size(info.VoiceRuntimeBytes)} voice engine from GitHub. GPU detection follows installation.")
        : Pick("将安装本地朗读引擎并检测 Vulkan 显卡。", "The local voice engine will be installed before Vulkan detection.");

    internal static string LlamaUnavailable => Pick("未找到可用的 llama.cpp 后端。请在「本地模型」中安装，或改用其他听写模型。",
        "No usable llama.cpp runtime. Install one under Local models or choose another dictation model.");

    internal static string Size(long bytes) => bytes is > 0 and < 1048576 ? "<1 MiB"
        : FormattableString.Invariant($"{bytes / 1048576d:0} MiB");

    internal static string Name(SpeechPack pack) => pack switch
    {
        SpeechPack.XAsr => "X-ASR",
        SpeechPack.QwenAsr => "Qwen3-ASR GGUF",
        SpeechPack.QwenAsrOnnx => "Qwen3-ASR ONNX",
        SpeechPack.Melo => "MeloTTS",
        SpeechPack.QwenTts => "Qwen3-TTS Q4",
        _ => throw new ArgumentOutOfRangeException(nameof(pack))
    };

    internal static string Describe(SpeechPack pack, SpeechPackInfo info, bool showInstalled = true)
    {
        var use = pack switch
        {
            SpeechPack.XAsr => Pick("中英实时", "ZH/EN live"),
            SpeechPack.QwenAsr => "llama.cpp",
            SpeechPack.QwenAsrOnnx => Pick("旧版", "Legacy"),
            SpeechPack.Melo => Pick("中英女声", "ZH/EN"),
            _ => Pick("九种音色", "9 voices")
        };
        var state = !info.Supported ? Pick("不可用", "Unavailable")
            : showInstalled && info.Installed ? Pick("已安装", "Installed")
            : !info.Installed && info.RemainingBytes == 0 ? Pick("待校验", "Verify")
            : Size(info.Installed ? info.TotalBytes : info.RemainingBytes);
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
