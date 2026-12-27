using PingYi.Infrastructure;

namespace PingYi.Core.Tests;

public sealed class SpeechSetupTests
{
    [Fact]
    public void Recommendation_uses_the_local_cpu_and_available_memory_on_supported_desktops()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        var actual = SpeechHardwareProbe.Read(TranslationLoad.Api);
        Assert.Equal(Environment.ProcessorCount, actual.Threads);
        Assert.Equal(System.Runtime.Intrinsics.X86.Avx2.IsSupported, actual.SupportsAvx2);
        Assert.True(actual.AvailableMiB > 0);
        Assert.Equal(TranslationLoad.Api, actual.Translation);
    }

    [Theory]
    [InlineData(4, 32000, true, TranslationLoad.DedicatedGpu, SpeechPack.XAsr, SpeechPack.Melo)]
    [InlineData(32, 1024, true, TranslationLoad.DedicatedGpu, SpeechPack.XAsr, SpeechPack.Melo)]
    [InlineData(32, 0, true, TranslationLoad.Unknown, SpeechPack.XAsr, SpeechPack.Melo)]
    [InlineData(8, 4096, true, TranslationLoad.DedicatedGpu, SpeechPack.QwenAsr, SpeechPack.Melo)]
    [InlineData(8, 4096, true, TranslationLoad.SharedGpu, SpeechPack.XAsr, SpeechPack.Melo)]
    [InlineData(8, 4096, true, TranslationLoad.Cpu, SpeechPack.XAsr, SpeechPack.Melo)]
    [InlineData(12, 6144, true, TranslationLoad.DedicatedGpu, SpeechPack.QwenAsr, SpeechPack.QwenTts)]
    [InlineData(12, 6144, true, TranslationLoad.Cpu, SpeechPack.QwenAsr, SpeechPack.Melo)]
    [InlineData(14, 7168, true, TranslationLoad.Cpu, SpeechPack.QwenAsr, SpeechPack.QwenTts)]
    [InlineData(16, 16000, false, TranslationLoad.DedicatedGpu, SpeechPack.QwenAsr, SpeechPack.Melo)]
    [InlineData(16, 16000, true, TranslationLoad.Api, SpeechPack.QwenAsr, SpeechPack.QwenTts)]
    public void Recommendations_reserve_headroom_for_translation(int threads, long free, bool avx2,
        TranslationLoad load, SpeechPack dictation, SpeechPack reading)
    {
        var options = new SpeechHardware(threads, free, avx2, load).Recommend();
        Assert.Equal(dictation, options.Dictation);
        Assert.Equal(reading, options.Reading);
    }

    [Fact]
    public void Uses_actual_translation_device_and_os_available_memory()
    {
        var gpu = new RuntimeDevice("vulkan", "Vulkan0", "Radeon RX 7900 XT", 20480, 14000);
        Assert.Equal(TranslationLoad.DedicatedGpu, SpeechHardware.Classify("vulkan", gpu));
        Assert.Equal(TranslationLoad.SharedGpu, SpeechHardware.Classify("vulkan", gpu with { Name = "Intel Iris Xe" }));
        Assert.Equal(TranslationLoad.Cpu, SpeechHardware.Classify("cpu", gpu));
        Assert.Equal(TranslationLoad.Unknown, SpeechHardware.Classify("vulkan", null));
        Assert.Equal(8192, SpeechHardwareProbe.ParseAvailableMiB(["MemFree: 100 kB", "MemAvailable:    8388608 kB"]));
        Assert.Equal(0, SpeechHardwareProbe.ParseAvailableMiB(["MemAvailable: -1 kB"]));
        Assert.Equal(0, SpeechHardwareProbe.ParseAvailableMiB(["MemTotal: 8388608 kB"]));
    }

    [Fact]
    public void Legacy_voice_preferences_and_independent_switches_round_trip()
    {
        var root = Directory.CreateTempSubdirectory("pingyi-voice-options-");
        try
        {
            SpeechProvider Open() => new(root.FullName, root.FullName);
            Assert.False(Open().HasSavedOptions);
            var file = Path.Combine(root.FullName, "speech-options.txt");
            File.WriteAllLines(file, ["XAsr", "Melo", "Serena", "125"]);
            var provider = Open();
            Assert.True(provider.HasSavedOptions);
            Assert.Equal(new SpeechOptions(Speaker: "Serena", Speed: 125), provider.Options);
            Assert.True(provider.Options.AutoReadTranslation);
            var hardware = new SpeechHardware(32, 18000, true, TranslationLoad.DedicatedGpu);
            Assert.Equal(provider.Options, SpeechSetup.InitialSelection(provider, hardware));
            foreach (var dictation in new[] { false, true })
            {
                var next = provider.Options with { DictationEnabled = dictation, ReadingEnabled = !dictation };
                provider.Save(next);
                Assert.Equal(next, Open().Options);
                var manual = next with { AutoReadTranslation = false };
                provider.Save(manual);
                Assert.Equal(manual, Open().Options);
                var pinned = manual with { ReadingDevice = "cpu", DictationDevice = "gpu" };
                provider.Save(pinned);
                Assert.Equal(pinned, Open().Options);
                provider.Save(next with { AutoReadTranslation = true });
                Assert.True(Open().Options.AutoReadTranslation);
            }
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task Speech_status_notifies_on_dictation_install_and_cancel_but_not_tts_install()
    {
        var root = Directory.CreateTempSubdirectory("pingyi-dictation-state-");
        try
        {
            var service = new SpeechProvider(root.FullName, root.FullName);
            var states = new List<string>();
            service.DictationStatusChanged += (_, _) => states.Add(DictationStatus.Inspect(service).Readiness.Reason);
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            foreach (var pack in new[] { SpeechPack.Melo, SpeechPack.XAsr })
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    service.InstallAsync(pack, new Progress<double>(), stop.Token));
            Assert.False(service.Busy);
            service.Save(new SpeechOptions { DictationEnabled = false });
            Assert.Equal(["dictation-installing", "dictation-missing", "dictation-disabled"], states);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void A_resumable_asset_reduces_the_download_without_being_treated_as_installed()
    {
        var root = Directory.CreateTempSubdirectory("pingyi-download-estimate-");
        try
        {
            var service = new SpeechPackages(root.FullName);
            var pack = SpeechPack.QwenTts;
            var assets = SpeechPackage.Get(pack).Assets;
            var expected = assets.Sum(asset => asset.Size);
            var status = service.Inspect(pack);
            Assert.Equal(new SpeechPackInfo(false, expected, expected), status);
            foreach (var asset in assets)
            {
                using var part = File.Create(service.Folder(pack) + "." + asset.Hash[..12] + ".part");
                part.SetLength(123);
            }
            Assert.Equal(new SpeechPackInfo(false, expected, expected - 246), service.Inspect(pack));
        }
        finally { root.Delete(true); }
    }
}
