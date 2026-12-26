namespace PingYi.Core;

public enum TranslationLoad { Unknown, Cpu, SharedGpu, DedicatedGpu, Api }

public sealed record SpeechHardware(int Threads, long AvailableMiB, bool SupportsAvx2, TranslationLoad Translation)
{
    public static TranslationLoad Classify(string? backend, RuntimeDevice? device)
    {
        if (backend == "cpu") return TranslationLoad.Cpu;
        if (backend == null || device is not { IsHardwareGpu: true }) return TranslationLoad.Unknown;
        return device.LikelySharedMemory ? TranslationLoad.SharedGpu : TranslationLoad.DedicatedGpu;
    }

    // These are conservative suggestions, not minimum requirements. Speech is
    // always CPU-only. Reserve more capacity when translation may share the CPU
    // or system RAM. Free memory is sampled after the translation model loads.
    public SpeechOptions Recommend()
    {
        var dedicated = Translation == TranslationLoad.DedicatedGpu;
        var threads = Threads - (dedicated ? 0 : 2);
        var memory = AvailableMiB - (dedicated ? 0 : 1024);
        var asr = threads >= 8 && memory >= 4096 ? SpeechPack.QwenAsr : SpeechPack.XAsr;
        var tts = SupportsAvx2 && threads >= 12 && memory >= 6144 ? SpeechPack.QwenTts : SpeechPack.Melo;
        return new(asr, tts);
    }
}

public readonly record struct SpeechPackInfo(bool Installed, long TotalBytes, long RemainingBytes, bool Supported = true);

public static class SpeechSetup
{
    public static SpeechOptions InitialSelection(ISpeechProvider speech, SpeechHardware hardware)
    {
        var current = speech.Options;
        var recommended = hardware.Recommend();
        var selection = speech.HasSavedOptions ? current : current with
        {
            Dictation = Reuse(recommended.Dictation, SpeechPack.XAsr, SpeechPack.QwenAsr),
            Reading = Reuse(recommended.Reading, SpeechPack.Melo, SpeechPack.QwenTts)
        };
        if (!hardware.SupportsAvx2) selection = selection with { Reading = SpeechPack.Melo };
        return selection;

        SpeechPack Reuse(SpeechPack best, SpeechPack light, SpeechPack enhanced)
        {
            var other = best == light ? enhanced : light;
            return !speech.Installed(best) && speech.Installed(other) ? other : best;
        }
    }

    public static IEnumerable<SpeechPack> Selected(SpeechOptions options)
    {
        if (options.DictationEnabled) yield return options.Dictation;
        if (options.ReadingEnabled) yield return options.Reading;
    }
}
