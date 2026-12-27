using PingYi.Infrastructure;

namespace PingYi.Core.Tests;

public sealed class SpeechComputeTests
{
    private static readonly SpeechComputeDevice Small = new("directml", 1, "RX 6650 XT", 8192, 6500, false, "07:00.0");
    private static readonly SpeechComputeDevice Large = new("directml", 0, "RX 7900 XT", 20480, 16200, false, "03:00.0");
    private static readonly SpeechComputeDevice Vulkan = Large with { Backend = "vulkan", Index = 1 };

    [Fact]
    public void Automatic_choices_respect_backend_cpu_capacity_and_available_memory()
    {
        SpeechComputeDevice[] devices = [Small, Large, Vulkan];
        Assert.Null(SpeechComputeDevice.Resolve(SpeechPack.XAsr, "auto", devices, 4));
        Assert.Null(SpeechComputeDevice.Resolve(SpeechPack.QwenAsrOnnx, "auto", devices, 16));
        Assert.Same(Large, SpeechComputeDevice.Resolve(SpeechPack.QwenAsrOnnx, "auto", devices, 6));
        Assert.Null(SpeechComputeDevice.Resolve(SpeechPack.QwenAsr, "gpu", devices, 6));
        Assert.Same(Large, SpeechComputeDevice.Resolve(SpeechPack.XAsr, "gpu", devices, 32));
        Assert.Same(Vulkan, SpeechComputeDevice.Resolve(SpeechPack.QwenTts, "auto", devices, 32));
        Assert.Same(Small, SpeechComputeDevice.Resolve(SpeechPack.Melo, "gpu", [Small, Large with { FreeMiB = 1000 }]));
        Assert.Null(SpeechComputeDevice.Resolve(SpeechPack.QwenTts, "gpu", [Small, Large]));
        Assert.Null(SpeechComputeDevice.Resolve(SpeechPack.QwenTts, "auto", [Vulkan with { FreeMiB = 1800 }]));
        Assert.Null(SpeechComputeDevice.Resolve(SpeechPack.Melo, "gpu", [Small with { Shared = true }]));
        Assert.Null(SpeechComputeDevice.Resolve(SpeechPack.Melo, "cpu", devices));
        Assert.Null(SpeechComputeDevice.Resolve(SpeechPack.QwenTts, "gpu", [Vulkan with { Name = "llvmpipe" }]));
    }

    [Fact]
    public void Pinned_gpu_follows_hardware_across_index_changes_and_rejects_missing_or_ambiguous_devices()
    {
        var moved = Small with { Index = 0, FreeMiB = 1000 };
        Assert.Same(moved, SpeechComputeDevice.Resolve(SpeechPack.XAsr, Small.Key, [Large with { Index = 1 }, moved]));
        Assert.Throws<SpeechDeviceUnavailableException>(() => SpeechComputeDevice.Resolve(SpeechPack.QwenAsr, Small.Key, [Large]));
        Assert.Throws<SpeechDeviceUnavailableException>(() => SpeechComputeDevice.Resolve(SpeechPack.Melo, Small.Key, [Small, moved]));
        Assert.Throws<SpeechDeviceUnavailableException>(() => SpeechComputeDevice.Resolve(SpeechPack.QwenTts, Small.Key, [Small, Vulkan]));
        Assert.Equal("auto", SpeechComputeDevice.Normalize("cpu\nunknown", SpeechPack.Melo));
        Assert.Equal("auto", SpeechComputeDevice.Normalize(Vulkan.Key, SpeechPack.Melo));
    }

    [Fact]
    public void Old_options_migrate_without_changing_voice_and_independent_device_pins_persist()
    {
        var root = Directory.CreateTempSubdirectory("speech-devices-");
        try
        {
            var path = Path.Combine(root.FullName, "speech-options.txt");
            File.WriteAllLines(path, ["QwenAsr", "QwenTts", "Ryan", "125", "0", "1"]);
            SpeechProvider Open() => new(root.FullName, root.FullName);
            var original = new SpeechOptions(SpeechPack.QwenAsr, SpeechPack.QwenTts, "Ryan", 125)
            { DictationEnabled = false };
            Assert.Equal(original, Open().Options);
            var next = original with { Dictation = SpeechPack.QwenAsrOnnx, DictationDevice = Small.Key, ReadingDevice = Vulkan.Key };
            Open().Save(next);
            Assert.Equal(next, Open().Options);
            Assert.DoesNotContain(Small.Name, File.ReadAllText(path));
            next = next with { DictationDevice = "gpu", ReadingDevice = "cpu", ReadingEnabled = false };
            Open().Save(next);
            Assert.Equal(next, Open().Options);
            Open().Save(original);
            Assert.Equal(6, File.ReadAllLines(path).Length);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void Gguf_and_translation_share_the_inventory_and_pins_but_native_voice_uses_its_own_indices()
    {
        var one = new RuntimeDevice("vulkan", "Vulkan0", Small.Name, Small.TotalMiB, Small.FreeMiB);
        var two = new RuntimeDevice("vulkan", "Vulkan1", Large.Name, Large.TotalMiB, Large.FreeMiB);
        RuntimeDevice[] devices = [one, two];
        var key = RuntimeDeviceChoice.Encode(one, devices);
        var list = ManagedModelService.SpeechInventory("vulkan", devices, "auto", key, null, 0);
        SpeechComputeDevice[] combined = [Vulkan, Small, Large, .. list];
        Assert.Equal(key, list[0].Key);
        Assert.Equal(key, new SpeechOptions(SpeechPack.QwenAsr) { DictationDevice = key }.Normalize().DictationDevice);
        Assert.Same(list[0], SpeechComputeDevice.Resolve(SpeechPack.QwenAsr, "auto", combined, 32));
        Assert.Same(list[1], SpeechComputeDevice.Resolve(SpeechPack.QwenAsr, "gpu", combined));
        Assert.Same(list[1], SpeechComputeDevice.Resolve(SpeechPack.QwenAsr, list[1].Key, combined));
        Assert.Same(Vulkan, SpeechComputeDevice.Resolve(SpeechPack.QwenTts, "auto", combined));
        Assert.Equal("auto", SpeechComputeDevice.Normalize(key, SpeechPack.QwenTts));
        var changed = ManagedModelService.SpeechInventory("vulkan", [two], "vulkan", key, null, 0);
        Assert.Throws<SpeechDeviceUnavailableException>(() => SpeechComputeDevice.Resolve(SpeechPack.QwenAsr, key, changed));
        Assert.Throws<SpeechDeviceUnavailableException>(() => SpeechComputeDevice.Resolve(SpeechPack.QwenAsr, Vulkan.Key, combined));
    }

    [Fact]
    public void Automatic_dictation_reserves_memory_and_honors_translation_cpu_without_disabling_explicit_gpu()
    {
        var gpu = new RuntimeDevice("rocm", "ROCm0", Large.Name, Large.TotalMiB, 2048);
        var list = ManagedModelService.SpeechInventory("rocm", [gpu], "cpu", "auto", null, 0);
        Assert.Null(SpeechComputeDevice.Resolve(SpeechPack.QwenAsr, "auto", list));
        Assert.Same(list[0], SpeechComputeDevice.Resolve(SpeechPack.QwenAsr, "gpu", list));
        Assert.Same(list[0], SpeechComputeDevice.Resolve(SpeechPack.QwenAsr, list[0].Key, list));
        var full = list[0] with { FreeMiB = 2047, TranslationOnCpu = false };
        Assert.Null(SpeechComputeDevice.Resolve(SpeechPack.QwenAsr, "auto", [full]));
        Assert.Null(SpeechComputeDevice.Resolve(SpeechPack.QwenAsr, "gpu", [full]));
        Assert.Same(full, SpeechComputeDevice.Resolve(SpeechPack.QwenAsr, full.Key, [full]));
    }

    [Fact]
    public void Installed_legacy_dictation_remains_offline_until_an_explicit_gguf_selection()
    {
        var root = Directory.CreateTempSubdirectory("speech-upgrade-");
        try
        {
            var folder = new SpeechPackages(Path.Combine(root.FullName, "speech")).Folder(SpeechPack.QwenAsrOnnx);
            Directory.CreateDirectory(folder);
            foreach (var asset in SpeechPackage.Get(SpeechPack.QwenAsrOnnx).Assets)
            {
                var file = Path.Combine(folder, asset.FileName!);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                using var data = File.Create(file);
                data.SetLength(asset.Size);
            }
            var fileName = Path.Combine(root.FullName, "speech-options.txt");
            File.WriteAllLines(fileName, ["QwenAsr", "QwenTts", "Eric", "125", "1", "0", Small.Key, Vulkan.Key]);
            var saved = File.ReadAllBytes(fileName);
            SpeechProvider Open() => new(root.FullName, root.FullName);
            var old = Open();
            Assert.Equal(SpeechPack.QwenAsrOnnx, old.Options.Dictation);
            Assert.Equal(Small.Key, old.Options.DictationDevice);
            Assert.Equal("dictation-ready", DictationStatus.Inspect(old).Readiness.Reason);
            Assert.Equal(saved, File.ReadAllBytes(fileName));
            var next = old.Options with { Dictation = SpeechPack.QwenAsr, DictationDevice = "auto" };
            old.Save(next);
            Assert.Equal(next, Open().Options);
            Assert.True(old.Installed(SpeechPack.QwenAsrOnnx));
            Assert.False(old.Installed(SpeechPack.QwenAsr));
        }
        finally { root.Delete(true); }
    }
}
