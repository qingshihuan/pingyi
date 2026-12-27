using System.Formats.Tar;
using PingYi.Infrastructure;

namespace PingYi.Core.Tests;

public sealed class SpeechTests
{
    [Fact]
    public void Defaults_and_voices_follow_the_actual_target_language()
    {
        Assert.Equal(new SpeechOptions(), new SpeechOptions(SpeechPack.Melo, SpeechPack.XAsr, "other", 0).Normalize());
        Assert.Equal("chinese", SpeechOptions.Language(SpeechPack.Melo, "zh-Hant"));
        Assert.Null(SpeechOptions.Language(SpeechPack.Melo, "ja"));
        Assert.Null(SpeechOptions.Language(SpeechPack.QwenTts, "ar"));
        Assert.Equal("ono_anna", new SpeechOptions().Voice(SpeechOptions.Language(SpeechPack.QwenTts, "ja")!));
        Assert.Equal("serena", new SpeechOptions(Speaker: "Serena").Voice("english"));
        var input = new string('a', 144) + "🎤。Hello!\n你好！";
        var chunks = SpeechOptions.Sentences(input).ToArray();
        Assert.Equal(input.Replace("\n", ""), string.Concat(chunks));
        Assert.All(chunks, text => Assert.InRange(text.Length, 1, 146));
    }

    [Fact]
    public void Only_explicit_members_of_the_selected_voice_package_can_be_extracted()
    {
        using var archive = new MemoryStream();
        using (var writer = new TarWriter(archive, leaveOpen: true))
            foreach (var name in new[] { "root/../unsafe", "root/extra", "root/tokens.txt" })
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream([1]) });
        archive.Position = 0;
        var scratch = Directory.CreateTempSubdirectory("speech-");
        try
        {
            var dir = scratch.CreateSubdirectory("stage");
            var model = SpeechPackage.Get(SpeechPack.XAsr);
            model.Extract(archive, dir.FullName, CancellationToken.None);
            Assert.False(model.Complete(dir.FullName));
            Assert.Equal("tokens.txt", Assert.Single(scratch.GetFiles("*", SearchOption.AllDirectories)).Name);
        }
        finally { scratch.Delete(true); }
    }

    // Opt in with a directory containing the four original, checksum-pinned
    // archives/weights and the native adapters in the test output directory.
    [Fact]
    public async Task Offline_synthetic_round_trip_when_test_models_are_provided()
    {
        if (Environment.GetEnvironmentVariable("PINGYI_SPEECH_TEST_ASSETS") is not { Length: > 0 } assets) return;
        var packages = new SpeechPackages(Path.GetRelativePath(Environment.CurrentDirectory,
            Path.Combine(assets, "models", "speech")));
        // These four assets exercise the native adapters. The GGUF recognizer
        // uses llama-server, not the in-process sherpa-onnx decoder below.
        foreach (var pack in new[] { SpeechPack.XAsr, SpeechPack.QwenAsrOnnx, SpeechPack.Melo, SpeechPack.QwenTts })
        {
            if (packages.Installed(pack)) continue;
            var folder = packages.Folder(pack);
            Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
            if (pack == SpeechPack.QwenAsrOnnx)
            {
                File.Copy(Path.Combine(assets, "qwen-asr.tar.bz2"),
                    folder + "." + SpeechPackage.LegacyAsrHash[..12] + ".part", true);
                await packages.InstallAsync(pack, new Progress<double>(), CancellationToken.None);
                Assert.True(packages.Installed(pack));
                continue;
            }
            foreach (var asset in SpeechPackage.Get(pack).Assets)
            {
                var name = pack switch
                {
                    SpeechPack.XAsr => "x.tar.bz2",
                    _ => Path.GetFileName(asset.Url)
                };
                var file = Path.Combine(assets, name);
                Assert.Equal(asset.Size, new FileInfo(file).Length);
                File.Copy(file, folder + "." + asset.Hash[..12] + ".part", true);
            }
            await packages.InstallAsync(pack, new Progress<double>(), CancellationToken.None);
            Assert.True(packages.Installed(pack));
        }
        foreach (var pack in new[] { SpeechPack.Melo, SpeechPack.QwenTts })
        {
            using var voice = new SpeechVoice(packages.Folder(pack), new SpeechOptions(Reading: pack), "chinese");
            var pcm = new List<float>();
            voice.Generate("欢迎使用语音听写，今天的天气很好。", pcm.AddRange);
            Assert.True(pcm.Count > voice.SampleRate && pcm.Any(x => Math.Abs(x) > .01));
            var samples = Enumerable.Range(0, (int)(pcm.Count * 16000L / voice.SampleRate))
                .Select(i => pcm[(int)(i * (long)voice.SampleRate / 16000)]).ToList();
            foreach (var asr in new[] { SpeechPack.XAsr, SpeechPack.QwenAsrOnnx })
            {
                using var decoder = new DictationDecoder(asr, packages.Folder(asr));
                foreach (var frame in samples.Chunk(320)) decoder.Feed(frame);
                var transcript = decoder.Finish(samples);
                Assert.True(transcript.Contains("天气") || transcript.Contains("欢迎"), $"{pack} to {asr}");
            }
        }
    }
}
