namespace PingYi.Core;

public sealed record ManagedRuntimeBackend(
    string Id,
    string DisplayName,
    string Description)
{
    public string LocalizedDisplayName => IsEnglishCulture ? Id switch
    {
        "auto" => "Automatic (default)",
        "cuda12" => "NVIDIA · CUDA 12",
        "cuda13" => "NVIDIA · CUDA 13",
        "rocm" => "AMD · ROCm / HIP",
        "vulkan" => "GPU · Vulkan",
        "cpu" => "CPU only",
        _ => DisplayName
    } : DisplayName;

    public string LocalizedDescription => IsEnglishCulture ? Id switch
    {
        "auto" => "Use a compatible GPU when available; fall back to CPU if no GPU is usable or GPU startup fails. Reuse installed backends; new downloads require confirmation.",
        "cuda12" => "CUDA 12 for compatible NVIDIA GPUs/drivers; Windows uses 12.4, Linux 12.8 in the bundled catalogue. No silent fallback.",
        "cuda13" => "CUDA 13 for Turing or newer NVIDIA GPUs and compatible drivers. No silent fallback.",
        "rocm" => "AMD ROCm/HIP; actual device and driver support must pass a runtime probe. No silent fallback.",
        "vulkan" => "Use the Vulkan GPU backend only. Supports AMD, NVIDIA, and Intel; does not fall back to CPU.",
        "cpu" => "Do not use a discrete GPU. Slower, but offers the broadest compatibility and portability.",
        _ => Description
    } : Description;

    public override string ToString() => LocalizedDisplayName;

    private static bool IsEnglishCulture =>
        !string.Equals(System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName, "zh", StringComparison.OrdinalIgnoreCase);
}

public static class ManagedRuntimeBackends
{
    public static ManagedRuntimeBackend Auto { get; } = new(
        "auto",
        "自动检测（默认）",
        "自动使用适用的显卡；无可用显卡或显卡后端启动失败时回退 CPU。优先复用已安装后端，新下载需主动确认。");

    public static ManagedRuntimeBackend Vulkan { get; } = new(
        "vulkan",
        "通用显卡 · Vulkan",
        "只使用 Vulkan 显卡后端，支持 AMD、NVIDIA 与 Intel；失败时不会回退 CPU。");

    public static ManagedRuntimeBackend Cpu { get; } = new(
        "cpu",
        "仅 CPU",
        "不使用独立显卡；速度较慢，但兼容性与可移植性最高。");

    public static ManagedRuntimeBackend Cuda12 { get; } = new("cuda12", "NVIDIA · CUDA 12", "兼容 NVIDIA 显卡。内置清单 Windows 为 CUDA 12.4，Linux 为 12.8；手动选择失败不静默回退。");
    public static ManagedRuntimeBackend Cuda13 { get; } = new("cuda13", "NVIDIA · CUDA 13", "面向 Turing 及更新架构，需兼容驱动；手动选择失败不静默回退。");
    public static ManagedRuntimeBackend Rocm { get; } = new("rocm", "AMD · ROCm / HIP", "AMD 专用后端；以实际设备枚举和模型验证为准，手动选择失败不静默回退。");
    public static ManagedRuntimeBackend Default => Auto;
    public static IReadOnlyList<ManagedRuntimeBackend> All { get; } = [Auto, Vulkan, Cuda12, Cuda13, Rocm, Cpu];

    public static string Normalize(string? id) => All.Any(candidate =>
        string.Equals(candidate.Id, id?.Trim(), StringComparison.OrdinalIgnoreCase))
        ? id!.Trim().ToLowerInvariant()
        : Default.Id;

    public static ManagedRuntimeBackend Get(string? id) => All.First(candidate =>
        string.Equals(candidate.Id, Normalize(id), StringComparison.OrdinalIgnoreCase));
}

public sealed record ManagedModelFile(
    string FileName,
    long Size,
    string Sha256);

public sealed record ManagedMultimodalModel(
    string Id,
    string DisplayName,
    string Summary,
    string ModelScopeRepository,
    string Revision,
    string ModelAlias,
    string Quantization,
    string License,
    string ReleaseDate,
    string HardwareHint,
    ManagedModelFile ModelFile,
    ManagedModelFile ProjectorFile,
    bool IsRecommended = false)
{
    public long TotalSize => ModelFile.Size + ProjectorFile.Size;

    public string ModelScopePageUrl => $"https://modelscope.cn/models/{ModelScopeRepository}";

    public Uri BuildDownloadUri(ManagedModelFile file) => new(
        $"https://modelscope.cn/models/{ModelScopeRepository}/resolve/{Revision}/{Uri.EscapeDataString(file.FileName)}");

    public string LocalizedDisplayName => IsEnglishCulture ? Id switch
    {
        "qwen35-2b-q4" => "Qwen3.5 2B · Q4 balanced (recommended)",
        "qwen35-08b-q4" => "Qwen3.5 0.8B · Q4 lightweight",
        "qwen35-9b-q4" => "Qwen3.5 9B · Q4 large",
        "qwen35-2b-q8" => "Qwen3.5 2B · Q8 quality",
        "gemma4-e2b-q4" => "Gemma 4 E2B · Q4 latest",
        _ => DisplayName
    } : DisplayName;

    public string LocalizedSummary => IsEnglishCulture ? Id switch
    {
        "qwen35-2b-q4" => "A 2026 native multimodal model with balanced OCR, translation, and multilingual quality.",
        "qwen35-08b-q4" => "Fast for short selections. Check small print, numbers and complex sentences carefully.",
        "qwen35-9b-q4" => "For complex images and longer text. Uses more memory and takes longer to load.",
        "qwen35-2b-q8" => "Higher language-model fidelity for translation and small-text correction.",
        "gemma4-e2b-q4" => "Released in June 2026 with image understanding, OCR, translation, and 140+ language pretraining.",
        _ => Summary
    } : Summary;

    public string LocalizedHardwareHint => IsEnglishCulture ? Id switch
    {
        "qwen35-2b-q4" => "About 1.82 GiB; 4 GB VRAM may work, 6 GB is safer, and CPU-only mode is supported.",
        "qwen35-08b-q4" => "About 0.69 GiB to download. Try this for CPU-only or low-VRAM devices.",
        "qwen35-9b-q4" => "About 6.15 GiB to download. Recommended for 12 GB or more VRAM. CPU inference can be slow.",
        "qwen35-2b-q8" => "About 2.50 GiB; 6 GB or more VRAM is recommended, with CPU-only mode also supported.",
        "gemma4-e2b-q4" => "About 3.17 GiB; 8 GB VRAM is recommended, with automatic CPU fallback on low-memory devices.",
        _ => HardwareHint
    } : HardwareHint;

    public override string ToString() => LocalizedDisplayName;

    private static bool IsEnglishCulture =>
        !string.Equals(System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName, "zh", StringComparison.OrdinalIgnoreCase);
}

public static class ManagedMultimodalModels
{
    public static IReadOnlyList<ManagedMultimodalModel> All { get; } =
    [
        new(
            "qwen35-2b-q4",
            "Qwen3.5 2B · Q4 平衡版（推荐）",
            "2026 新版原生多模态模型；OCR、翻译与多语言能力均衡。",
            "unsloth/Qwen3.5-2B-GGUF",
            "90057e31161eb95cc0bc1413c4f53b44de9b49c8",
            "pingyi-qwen3.5-2b-q4",
            "Q4_K_M + F16 mmproj",
            "Apache-2.0",
            "2026-03",
            "约 1.82 GiB；4 GB 显存可尝试，6 GB 更稳，也可纯 CPU 运行",
            new ManagedModelFile(
                "Qwen3.5-2B-Q4_K_M.gguf",
                1_280_835_840,
                "aaf42c8b7c3cab2bf3d69c355048d4a0ee9973d48f16c731c0520ee914699223"),
            new ManagedModelFile(
                "mmproj-F16.gguf",
                668_227_264,
                "7035e9cb8d7c6a9681d07eef9a364783e86ea4cd73faab2eabb4f43a101830c7"),
            true),
        new(
            "qwen35-08b-q4",
            "Qwen3.5 0.8B · Q4 轻量版",
            "适合短句和小范围截图。小字、数字和复杂句子建议核对原文。",
            "unsloth/Qwen3.5-0.8B-GGUF",
            "88467eb7c8e3b6e7894c794f373050d4dbc6ae8a",
            "pingyi-qwen3.5-0.8b-q4",
            "Q4_K_M + F16 mmproj",
            "Apache-2.0",
            "2026-03",
            "下载约 0.69 GiB，适合纯 CPU 或显存较小的设备。",
            new ManagedModelFile("Qwen3.5-0.8B-Q4_K_M.gguf", 532_517_120,
                "bd258782e35f7f458f8aced1adc053e6e92e89bc735ba3be89d38a06121dc517"),
            new ManagedModelFile("mmproj-F16.gguf", 204_987_232,
                "56e4c6cfe73b0c82e3e82bc518d7591997e61d81f723fc41a586f4fa69ea2453")),
        new(
            "qwen35-9b-q4",
            "Qwen3.5 9B · Q4 大模型版",
            "可用于复杂图片和较长文本，加载时间较长，内存占用较高。",
            "unsloth/Qwen3.5-9B-GGUF",
            "ae90f0d1c1be2b9250b0ef68265615f6fe3c777b",
            "pingyi-qwen3.5-9b-q4",
            "Q4_K_M + F16 mmproj",
            "Apache-2.0",
            "2026-03",
            "下载约 6.15 GiB，建议 12 GB 以上显存，纯 CPU 推理可能较慢。",
            new ManagedModelFile("Qwen3.5-9B-Q4_K_M.gguf", 5_680_522_464,
                "03b74727a860a56338e042c4420bb3f04b2fec5734175f4cb9fa853daf52b7e8"),
            new ManagedModelFile("mmproj-F16.gguf", 918_166_080,
                "f70dc3509053962b0d0d3ee8a7eacebf5d60aa560cad78254ae8698516ae029f")),
        new(
            "qwen35-2b-q8",
            "Qwen3.5 2B · Q8 质量版",
            "保留更高语言模型精度，适合更重视翻译和小字纠错的设备。",
            "unsloth/Qwen3.5-2B-GGUF",
            "90057e31161eb95cc0bc1413c4f53b44de9b49c8",
            "pingyi-qwen3.5-2b-q8",
            "Q8_0 + F16 mmproj",
            "Apache-2.0",
            "2026-03",
            "约 2.50 GiB；建议 6 GB 以上显存，也可纯 CPU 运行",
            new ManagedModelFile(
                "Qwen3.5-2B-Q8_0.gguf",
                2_012_012_800,
                "1b04acba824817554f4ce23639bc8495ff70453b8fcb047900c731521021f2c1"),
            new ManagedModelFile(
                "mmproj-F16.gguf",
                668_227_264,
                "7035e9cb8d7c6a9681d07eef9a364783e86ea4cd73faab2eabb4f43a101830c7")),
        new(
            "gemma4-e2b-q4",
            "Gemma 4 E2B · Q4 新模型版",
            "2026-06 发布，覆盖图像理解、OCR、翻译与 140+ 语言预训练。",
            "ggml-org/gemma-4-E2B-it-GGUF",
            "34e71d56791f98eab2930e45acf4e42132203d21",
            "pingyi-gemma-4-e2b-q4",
            "Q4_0 + Q8_0 mmproj",
            "Apache-2.0",
            "2026-06",
            "约 3.17 GiB；建议 8 GB 显存，低显存时自动回退 CPU",
            new ManagedModelFile(
                "gemma-4-E2B-it-Q4_0.gguf",
                2_841_481_184,
                "8e30dff3ac4c8434c49a7036fa15564bdbb6044e42bf04550bf1a096ad7e6a52"),
            new ManagedModelFile(
                "mmproj-gemma-4-E2B-it-Q8_0.gguf",
                557_368_064,
                "9406f99c16d68cda4f1f0552192dcc99021ea1fc6d2fd50b1dc3ccf30d04b292"))
    ];

    public static ManagedMultimodalModel Recommended => All.First(model => model.IsRecommended);

    public static bool TryGet(string? id, out ManagedMultimodalModel model)
    {
        model = All.FirstOrDefault(candidate =>
                    string.Equals(candidate.Id, id?.Trim(), StringComparison.OrdinalIgnoreCase))!;
        return model is not null;
    }
}
