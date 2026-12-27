using System.Security.Cryptography;
using System.Text;

namespace PingYi.Core;

/// <summary>Native pins follow hardware. llama.cpp pins use the translation inventory fingerprint.</summary>
public sealed record SpeechComputeDevice(string Backend, int Index, string Name, long TotalMiB,
    long FreeMiB, bool Shared, string HardwareId)
{
    public string? RuntimeKey { get; private init; }
    public bool TranslationDevice { get; init; }
    public bool TranslationOnCpu { get; init; }
    public int BackendPriority { get; init; }
    public string Label => RuntimeKey == null
        ? $"{(Backend == "directml" ? "DirectML" : "Vulkan")} {Index} · {Name}"
        : (Backend switch { "cuda12" => "CUDA 12 · ", "cuda13" => "CUDA 13 · ", "rocm" => "ROCm · ", _ => "" })
            + $"{HardwareId} · {Name}";
    public string Key => RuntimeKey ?? Backend + "|" + Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes($"{Name}|{HardwareId}")))[..24];

    public static SpeechComputeDevice FromRuntime(RuntimeDevice device, IReadOnlyList<RuntimeDevice> inventory)
    {
        var key = RuntimeDeviceChoice.Encode(device, inventory);
        if (!RuntimeDeviceChoice.TryParse(key, out _, out var id, out _) || !inventory.Contains(device))
            throw new ArgumentException("Invalid runtime device.", nameof(device));
        var suffix = id.AsSpan().IndexOfAnyInRange('0', '9');
        var index = int.Parse(id.AsSpan(suffix), System.Globalization.CultureInfo.InvariantCulture);
        return new(device.Backend, index, device.Name, device.TotalMiB, device.FreeMiB, device.LikelySharedMemory, id)
            { RuntimeKey = key };
    }

    public static string BackendFor(SpeechPack pack) => pack switch
    {
        SpeechPack.QwenAsr => "llama",
        SpeechPack.QwenTts => "vulkan",
        _ => "directml"
    };

    public static string Normalize(string? value, SpeechPack pack)
    {
        if (value is "cpu" or "gpu") return value;
        if (pack == SpeechPack.QwenAsr) return RuntimeDeviceChoice.Normalize(value);
        if (value?.Split('|') is [var backend, { Length: 24 } id] && backend == BackendFor(pack)
            && id.All(char.IsAsciiHexDigitUpper)) return value;
        return "auto";
    }

    public static IEnumerable<SpeechComputeDevice> Compatible(SpeechPack pack, IReadOnlyList<SpeechComputeDevice> all) =>
        all.Where(d => (pack == SpeechPack.QwenAsr ? d.RuntimeKey != null :
                d.RuntimeKey == null && d.Backend == BackendFor(pack)) && d.Index >= 0 &&
            new RuntimeDevice(d.Backend, "", d.Name, d.TotalMiB, d.FreeMiB).IsHardwareGpu)
            .GroupBy(d => d.Key).Where(g => g.Count() == 1).Select(g => g.First());

    public static bool IsAutomatic(string choice) => choice is "auto" or "gpu";

    public static bool PreferCpu(SpeechPack pack, int threads) => pack switch
    {
        SpeechPack.XAsr => threads >= 4,
        SpeechPack.QwenAsrOnnx or SpeechPack.Melo => threads >= 12,
        _ => false
    };

    public static SpeechComputeDevice? Resolve(SpeechPack pack, string choice, IReadOnlyList<SpeechComputeDevice> all,
        int? threads = null)
    {
        if (choice == "cpu" || (choice == "auto" && PreferCpu(pack, threads ?? Environment.ProcessorCount))) return null;
        var devices = Compatible(pack, all).ToArray();
        if (!IsAutomatic(choice))
            return devices.FirstOrDefault(d => d.Key == choice) ?? throw new SpeechDeviceUnavailableException();
        if (choice == "auto" && devices.Any(d => d.TranslationOnCpu)) return null;

        // Leave room for inference buffers, the desktop and a resident translator.
        var minimumMiB = pack switch
        {
            SpeechPack.QwenAsr => 2048,
            SpeechPack.QwenAsrOnnx or SpeechPack.QwenTts => 3072,
            _ => 1536
        };
        return devices.Where(d => !d.Shared && d.FreeMiB >= minimumMiB)
            .OrderByDescending(d => choice == "auto" && d.TranslationDevice)
            .ThenBy(d => d.BackendPriority)
            .ThenByDescending(d => d.FreeMiB).ThenByDescending(d => d.TotalMiB).FirstOrDefault();
    }
}

public sealed class SpeechDeviceUnavailableException : InvalidOperationException;
