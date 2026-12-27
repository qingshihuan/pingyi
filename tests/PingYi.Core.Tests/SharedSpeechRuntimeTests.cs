using PingYi.Infrastructure;

namespace PingYi.Core.Tests;

public sealed class SharedSpeechRuntimeTests
{
    [Fact]
    public void Voice_uses_its_own_vulkan_pin_after_matching_translation_on_another_backend()
    {
        var translate = new RuntimeDevice("rocm", "ROCm0", "AMD Radeon A", 8192, 4000);
        var a = new SpeechComputeDevice("vulkan", 1, translate.Name, 8192, 4100, false, "03:00.0");
        var b = new SpeechComputeDevice("vulkan", 0, "AMD Radeon B", 16384, 10500, false, "07:00.0");
        var list = ManagedModelService.MatchVoiceDevices([a, b], [], "rocm", translate);
        Assert.Equal(a.Key, SpeechComputeDevice.Resolve(SpeechPack.QwenTts, "auto", list)?.Key);
        Assert.Equal(b.Key, SpeechComputeDevice.Resolve(SpeechPack.QwenTts, "gpu", list)?.Key);
        var crowded = ManagedModelService.MatchVoiceDevices([a with {FreeMiB = 2500}, b], [], "rocm", translate);
        Assert.Equal(b.Key, SpeechComputeDevice.Resolve(SpeechPack.QwenTts, "auto", crowded)?.Key);
        var duplicate = ManagedModelService.MatchVoiceDevices([a, b with { Name = a.Name }], [], "rocm", translate);
        Assert.DoesNotContain(duplicate, d => d.TranslationDevice);
        var cpu = ManagedModelService.MatchVoiceDevices([a, b], [], "cpu", null);
        Assert.Null(SpeechComputeDevice.Resolve(SpeechPack.QwenTts, "auto", cpu));
        Assert.Equal(a.Key, SpeechComputeDevice.Resolve(SpeechPack.QwenTts, a.Key, cpu)?.Key);
    }

    [Fact]
    public void Only_missing_voice_components_count_towards_download()
    {
        var weights = new SpeechPackInfo(true, 820, 0);
        var engine = new SpeechPackInfo(false, 13, 13);
        var both = SpeechProvider.VoiceInfo(weights with { Installed = false, RemainingBytes = 410 }, engine, true);
        Assert.Equal(833, both.TotalBytes);
        Assert.Equal(423, both.RemainingBytes);
        Assert.Equal(13, both.VoiceRuntimeBytes);
        Assert.True(both.VoiceRuntimePending);
        var missing = SpeechProvider.VoiceInfo(weights, engine, true);
        Assert.Equal(13, missing.RemainingBytes);
        Assert.False(missing.Installed);
        var offline = SpeechProvider.VoiceInfo(weights, engine with { RemainingBytes = 0 }, true);
        Assert.False(offline.Installed);
        Assert.True(offline.VoiceRuntimePending);
        Assert.Equal(0, offline.RemainingBytes);
        var ready = engine with { Installed = true, RemainingBytes = 0 };
        Assert.Equal(weights, SpeechProvider.VoiceInfo(weights, ready, true));
        Assert.False(SpeechProvider.VoiceInfo(weights, ready, false).Supported);
        Assert.False(SpeechProvider.VoiceInfo(weights, engine with { Supported = false }, true).Supported);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(320)]
    [InlineData(240000)]
    public void Pcm_frames_preserve_samples_and_following_worker_events(int count)
    {
        var input = Enumerable.Range(0, count).Select(i => (i % 101) / 100f).ToArray();
        using var data = new MemoryStream();
        using var output = new BinaryWriter(data);
        SpeechAudioPipe.Write(output, input);
        output.Write((byte)SpeechPhase.Finished);
        output.Flush();
        data.Position = 0;
        using var reader = new BinaryReader(data);
        Assert.Equal(SpeechAudioPipe.Segment, reader.ReadByte());
        Assert.Equal(input, SpeechAudioPipe.Read(reader));
        Assert.Equal((byte)SpeechPhase.Finished, reader.ReadByte());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(240001)]
    [InlineData(int.MaxValue)]
    public void Pcm_size_is_checked_before_allocation(int count)
    {
        using var input = new BinaryReader(new MemoryStream(BitConverter.GetBytes(count)));
        Assert.Throws<InvalidDataException>(() => SpeechAudioPipe.Read(input));
    }

    [Fact]
    public void Partial_worker_frame_and_gguf_sent_to_the_onnx_decoder_fail_closed()
    {
        using var input = new BinaryReader(new MemoryStream(BitConverter.GetBytes(16000)));
        Assert.Throws<EndOfStreamException>(() => SpeechAudioPipe.Read(input));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DictationDecoder(SpeechPack.QwenAsr, "."));
    }

    [Fact]
    public async Task Disposing_speech_blocks_late_installs_and_audio_sessions()
    {
        var scratch = Directory.CreateTempSubdirectory("pingyi-speech-shutdown-");
        try
        {
            var speech = new SpeechProvider(scratch.FullName, scratch.FullName);
            using var queued = speech.Dictate();
            await Task.WhenAll(speech.DisposeAsync().AsTask(), speech.DisposeAsync().AsTask());
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued.RunAsync(new Progress<SpeechProgress>(), default));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                speech.InstallAsync(SpeechPack.QwenAsr, new Progress<double>(), default));
            Assert.Null(speech.ActiveDictation);
            Assert.False(speech.Busy);
            Assert.Empty(scratch.GetFileSystemInfos());
        }
        finally { scratch.Delete(true); }
    }
}
